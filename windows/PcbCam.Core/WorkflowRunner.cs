using System.Diagnostics;
using System.IO;
using System.Text;

namespace PcbCam.Core;

public sealed record WorkflowProgress(int Percent, string Stage, string? Line = null);
public sealed record CarveraTransferOptions(string Host, string Folder);

public sealed class WorkflowRunner
{
    private readonly string _root;

    public WorkflowRunner(string root) => _root = root;

    private static string RubyExecutableName => OperatingSystem.IsWindows() ? "ruby.exe" : "ruby";

    private static string VenvPythonPath(string root) => Path.Combine(
        root, ".venv",
        OperatingSystem.IsWindows() ? "Scripts" : "bin",
        OperatingSystem.IsWindows() ? "python.exe" : "python");

    public static IReadOnlyList<string> Validate(string root)
    {
        var failures = new List<string>();
        if (!File.Exists(Path.Combine(root, "scripts", "new-project.rb")))
            failures.Add("PCB CAM workflow script is missing.");
        var python = Environment.GetEnvironmentVariable("PCB_CAM_PYTHON") ?? VenvPythonPath(root);
        if (!File.Exists(python))
            failures.Add($"Python environment is missing ({Path.GetRelativePath(root, python)}).");
        var configuredPowerShell = Environment.GetEnvironmentVariable("PCB_CAM_POWERSHELL");
        if (configuredPowerShell is not null && !File.Exists(configuredPowerShell))
            failures.Add("PCB_CAM_POWERSHELL does not point to a PowerShell executable.");
        if (FindOnPath(RubyExecutableName) is null)
            failures.Add($"Ruby is not available on PATH ({RubyExecutableName}).");
        var bundledStarter = Path.Combine(root, "tools", "project_starter", "bin", "project-starter");
        if (!File.Exists(bundledStarter))
            failures.Add("Bundled PCB project starter is missing from tools/project_starter.");
        var configuredStarter = Environment.GetEnvironmentVariable("PCB_CAM_LEGACY_NEW_PROJECT");
        if (configuredStarter is not null && !File.Exists(configuredStarter))
            failures.Add("PCB_CAM_LEGACY_NEW_PROJECT does not point to a project-starter script.");
        var homeFlatcam = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "flatcam", "camlib.py");
        var cygwinFlatcam = @"C:\cygwin64\home\taf2\flatcam\camlib.py";
        if (!File.Exists(homeFlatcam) && !(OperatingSystem.IsWindows() && File.Exists(cygwinFlatcam)))
            failures.Add("FlatCAM Beta source is missing from its expected checkout location.");
        return failures;
    }

    public async Task<string?> RunAsync(
        string zipPath,
        string projectPath,
        CarveraTransferOptions? carveraTransfer,
        string cutoutTool,
        IProgress<WorkflowProgress> progress,
        CancellationToken cancellationToken)
    {
        var ruby = FindOnPath(RubyExecutableName) ?? throw new InvalidOperationException("Ruby was not found on PATH.");
        var script = Path.Combine(_root, "scripts", "new-project.rb");
        var start = new ProcessStartInfo
        {
            FileName = ruby,
            WorkingDirectory = _root,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add(script);
        if (carveraTransfer is not null)
        {
            start.ArgumentList.Add("--carvera-upload");
            start.ArgumentList.Add("--carvera-host");
            start.ArgumentList.Add(carveraTransfer.Host);
            start.ArgumentList.Add("--carvera-folder");
            start.ArgumentList.Add(carveraTransfer.Folder);
        }
        start.ArgumentList.Add(projectPath);
        start.ArgumentList.Add(zipPath);
        start.Environment["PYTHONUNBUFFERED"] = "1";
        start.Environment["CUTOUT_TOOL"] = cutoutTool;

        using var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        var output = new StringBuilder();
        process.OutputDataReceived += (_, e) => HandleLine(e.Data, output, progress);
        process.ErrorDataReceived += (_, e) => HandleLine(e.Data, output, progress);

        progress.Report(new(3, "Starting project workflow…"));
        if (!process.Start())
            throw new InvalidOperationException("The PCB CAM workflow could not be started.");
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            await process.WaitForExitAsync(cancellationToken);
            process.WaitForExit(); // Drain redirected asynchronous output before evaluating the result.
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            throw;
        }

        var log = output.ToString();
        if (process.ExitCode != 0)
            throw new WorkflowException(process.ExitCode, log);

        progress.Report(new(100, "Machine files are ready."));
        return FindNotice(log, "Alignment warning:");
    }

    internal static string? FindNotice(string log, string prefix) =>
        log.Split('\n').FirstOrDefault(line => line.StartsWith(prefix, StringComparison.Ordinal))?.TrimEnd();

    private static void HandleLine(
        string? line,
        StringBuilder output,
        IProgress<WorkflowProgress> progress)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        lock (output) output.AppendLine(line);

        var normalized = line.ToLowerInvariant();
        var stage = normalized switch
        {
            var s when s.StartsWith("carvera work folder:") => new WorkflowProgress(87, "Creating Carvera work folder...", line),
            var s when s.StartsWith("carvera connected:") => new WorkflowProgress(89, "Connecting to Carvera...", line),
            var s when s.StartsWith("carvera upload:") => new WorkflowProgress(93, "Uploading files to Carvera...", line),
            var s when s.StartsWith("carvera transfer complete:") => new WorkflowProgress(95, "Carvera transfer complete...", line),
            var s when s.Contains("prepare.rb") || s.Contains("project_starter") => new WorkflowProgress(12, "Preparing Gerber layers…", line),
            var s when s.StartsWith("gerber:") => new WorkflowProgress(28, "Reading Gerber layers…", line),
            var s when s.StartsWith("excellon:") || s.StartsWith("split drill:") => new WorkflowProgress(40, "Preparing drill groups…", line),
            var s when s.StartsWith("alignment:") => new WorkflowProgress(48, "Creating alignment geometry…", line),
            var s when s.StartsWith("isolation:") || s.StartsWith("paint:") => new WorkflowProgress(58, "Creating machining geometry…", line),
            var s when s.StartsWith("cutout:") => new WorkflowProgress(68, "Creating board cutout…", line),
            var s when s.StartsWith("wrote:") => new WorkflowProgress(78, "FlatCAM project created…", line),
            var s when s.Contains("gen.all.ps1") || s.Contains("gen.all.sh") => new WorkflowProgress(84, "Generating Carvera NC files…", line),
            var s when s.StartsWith("flatcam project:") => new WorkflowProgress(96, "Finalizing output…", line),
            _ => new WorkflowProgress(-1, string.Empty, line),
        };
        progress.Report(stage);
    }

    private static string? FindOnPath(string executable)
    {
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            try
            {
                var candidate = Path.Combine(folder.Trim('"'), executable);
                if (File.Exists(candidate)) return candidate;
            }
            catch { /* Ignore malformed PATH entries. */ }
        }
        return null;
    }
}

public sealed class WorkflowException : Exception
{
    public int ExitCode { get; }
    public string Log { get; }

    public WorkflowException(int exitCode, string log)
        : base(WorkflowRunner.FindNotice(log, "Alignment error:") ?? $"PCB CAM stopped with exit code {exitCode}.")
    {
        ExitCode = exitCode;
        Log = log;
    }
}
