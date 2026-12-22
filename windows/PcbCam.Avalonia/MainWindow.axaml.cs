using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using PcbCam.Avalonia.Preview;
using PcbCam.Core;
using PcbCam.Core.Pcb;
using System.IO;
using System.Text.RegularExpressions;

namespace PcbCam.Avalonia;

public partial class MainWindow : Window
{
    private int _page = 1;
    private string? _zipPath;
    private string? _projectPath;
    private readonly string? _root;
    private CancellationTokenSource? _buildCancellation;
    private CancellationTokenSource? _previewCancellation;
    private bool _initialized;

    public MainWindow() : this(null)
    {
    }

    public MainWindow(string? initialZipPath)
    {
        InitializeComponent();
        _root = ProjectLocator.FindRoot();

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, Window_DragOver);
        AddHandler(DragDrop.DropEvent, Window_Drop);

        _initialized = true;
        if (initialZipPath is not null && File.Exists(initialZipPath)) SelectZip(initialZipPath);
    }

    private async void BrowseZip_Click(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose EasyEDA Gerber export",
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("Gerber ZIP") { Patterns = new[] { "*.zip" } } },
        });

        var path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
        if (path is not null) SelectZip(path);
    }

    private void Window_DragOver(object? sender, DragEventArgs e)
    {
        if (_buildCancellation is not null)
        {
            e.DragEffects = DragDropEffects.None;
            return;
        }
        e.DragEffects = GetDroppedZip(e.DataTransfer) is null ? DragDropEffects.None : DragDropEffects.Copy;
    }

    private void Window_Drop(object? sender, DragEventArgs e)
    {
        if (_buildCancellation is not null) return;
        var path = GetDroppedZip(e.DataTransfer);
        if (path is not null)
        {
            SelectZip(path);
            if (_page != 1) ShowPage(1);
        }
    }

    private static string? GetDroppedZip(IDataTransfer data)
    {
        var files = data.TryGetFiles();
        if (files is null) return null;
        foreach (var item in files)
        {
            var path = item.TryGetLocalPath();
            if (path is not null && File.Exists(path) && Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase))
                return path;
        }
        return null;
    }

    private void SelectZip(string path)
    {
        _zipPath = Path.GetFullPath(path);
        GerberTitle.Text = "Review your Gerber export";
        GerberSubtitle.Text = _zipPath;
        GerberError.Text = string.Empty;
        ProjectNameBox.Text = ProjectSlug(path);
        CarveraFolderBox.Text = "PCB-CAM/" + ProjectSlug(path);
        if (string.IsNullOrWhiteSpace(OutputFolderBox.Text))
            OutputFolderBox.Text = DefaultOutputFolder();
        _ = LoadPreviewAsync(_zipPath);
    }

    private async Task LoadPreviewAsync(string zipPath)
    {
        _previewCancellation?.Cancel();
        _previewCancellation?.Dispose();
        var cancellation = new CancellationTokenSource();
        _previewCancellation = cancellation;

        DropPanel.IsVisible = false;
        PreviewPanel.IsVisible = true;
        ChangeZipButton.IsVisible = true;
        PreviewBusy.IsVisible = true;
        PreviewBusyText.Text = "Reading Gerber layers…";
        PreviewSummary.Text = string.Empty;
        LayerList.Children.Clear();
        Preview3D.Scene = null;
        ExplodeSlider.Value = 0;

        try
        {
            // Parsing is pure computation, so it runs off the UI thread; the Avalonia geometry that
            // the scene builds from it has to be created back on this thread.
            var board = await Task.Run(() => BoardPreview.LoadFromZip(zipPath, cancellation.Token), cancellation.Token);
            if (cancellation.IsCancellationRequested || !ReferenceEquals(_previewCancellation, cancellation)) return;

            var scene = BoardScene.Create(board);
            Preview3D.Scene = scene;
            BuildLayerList(scene);
            PreviewSummary.Text = SummarizeBoard(board);
            PreviewBusy.IsVisible = false;
        }
        catch (OperationCanceledException)
        {
            // A newer ZIP took over.
        }
        catch (Exception ex)
        {
            if (!ReferenceEquals(_previewCancellation, cancellation)) return;
            PreviewBusy.IsVisible = true;
            PreviewBusyText.Text = "This export could not be previewed: " + ex.Message;
        }
    }

    private void BuildLayerList(BoardScene scene)
    {
        LayerList.Children.Clear();
        foreach (var layer in scene.Layers)
        {
            var swatch = new Border
            {
                Width = 11,
                Height = 11,
                CornerRadius = new CornerRadius(2),
                Background = new SolidColorBrush(layer.Color),
                BorderBrush = Brush("#00000022"),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
            };

            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = layer.Name, FontSize = 12, Foreground = Brush("#172033") });
            text.Children.Add(new TextBlock { Text = layer.Detail, FontSize = 10.5, Foreground = Brush("#8792A4") });

            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(swatch);
            row.Children.Add(text);

            var toggle = new CheckBox
            {
                Content = row,
                IsChecked = layer.IsVisible,
                Padding = new Thickness(6, 0, 0, 0),
                MinHeight = 0,
                Tag = layer,
            };
            toggle.IsCheckedChanged += LayerToggle_Changed;
            LayerList.Children.Add(toggle);
        }
    }

    private void LayerToggle_Changed(object? sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: SceneLayer layer } toggle) return;
        layer.IsVisible = toggle.IsChecked == true;
        Preview3D.RefreshLayers();
    }

    private static string SummarizeBoard(BoardPreview board)
    {
        var parts = new List<string>
        {
            $"{board.Gerbers.Count} Gerber layers",
            $"{board.HoleCount} drilled holes",
        };
        if (!board.Bounds.IsEmpty) parts.Add($"{board.Bounds.Width:0.0} × {board.Bounds.Height:0.0} mm");
        if (board.Warnings.Count > 0) parts.Add($"{board.Warnings.Count} parser notes");
        return string.Join(" · ", parts);
    }

    private void ViewTop_Click(object? sender, RoutedEventArgs e) => Preview3D.ViewFromTop();

    private void ViewBottom_Click(object? sender, RoutedEventArgs e) => Preview3D.ViewFromBottom();

    private void ViewReset_Click(object? sender, RoutedEventArgs e) => Preview3D.ResetView();

    private void Explode_Changed(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == RangeBase.ValueProperty) Preview3D.Explode = ExplodeSlider.Value;
    }

    private static string DefaultOutputFolder()
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (!string.IsNullOrWhiteSpace(desktop) && Directory.Exists(desktop)) return desktop;
        return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    private static string ProjectSlug(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        name = Regex.Replace(name, "^Gerber_", string.Empty, RegexOptions.IgnoreCase);
        name = Regex.Replace(name, "_PCB_.*$", string.Empty, RegexOptions.IgnoreCase);
        name = Regex.Replace(name, "_20[0-9]{2}-[0-9]{2}-[0-9]{2}$", string.Empty);
        name = Regex.Replace(name, "[^A-Za-z0-9_-]+", "_").Trim('_');
        return string.IsNullOrWhiteSpace(name) ? "pcb-project" : name;
    }

    private async void BrowseOutput_Click(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return;

        var start = Directory.Exists(OutputFolderBox.Text) ? OutputFolderBox.Text : DefaultOutputFolder();
        var startFolder = await topLevel.StorageProvider.TryGetFolderFromPathAsync(start);

        var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose the folder that will contain your PCB project",
            AllowMultiple = false,
            SuggestedStartLocation = startFolder,
        });

        var path = folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
        if (path is not null) OutputFolderBox.Text = path;
    }

    private async void Next_Click(object? sender, RoutedEventArgs e)
    {
        if (_page == 1)
        {
            if (_zipPath is null)
            {
                GerberError.Text = "Choose or drop an EasyEDA Gerber ZIP to continue.";
                return;
            }
            ShowPage(2);
            return;
        }

        if (_page == 2)
        {
            if (!ValidateProject()) return;
            ShowPage(3);
            await StartBuildAsync();
            return;
        }

        ResetWizard();
    }

    private bool ValidateProject()
    {
        ProjectError.Text = string.Empty;
        if (string.IsNullOrWhiteSpace(OutputFolderBox.Text) || !Directory.Exists(OutputFolderBox.Text))
        {
            ProjectError.Text = "Choose an existing output folder.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(ProjectNameBox.Text) || ProjectNameBox.Text.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            ProjectError.Text = "Enter a valid project folder name.";
            return false;
        }

        _projectPath = Path.GetFullPath(Path.Combine(OutputFolderBox.Text, ProjectNameBox.Text.Trim()));
        if (Directory.Exists(_projectPath) && RefreshExistingBox.IsChecked != true)
        {
            ProjectError.Text = "That project folder already exists. Enable refresh or choose another name.";
            return false;
        }
        if (UploadToCarveraBox.IsChecked == true)
        {
            if (string.IsNullOrWhiteSpace(CarveraHostBox.Text))
            {
                ProjectError.Text = "Enter the Carvera IP address.";
                return false;
            }
            if (!Regex.IsMatch(CarveraFolderBox.Text!.Trim(), "^[A-Za-z0-9][A-Za-z0-9._-]*(/[A-Za-z0-9][A-Za-z0-9._-]*)*$"))
            {
                ProjectError.Text = "Carvera work folder may contain letters, numbers, dots, underscores, hyphens, and / only.";
                return false;
            }
        }
        return true;
    }

    private async Task StartBuildAsync()
    {
        if (_root is null)
        {
            FinishWithError("The pcb-cam repository could not be found. Keep the app inside the repository, or set PCB_CAM_ROOT.");
            return;
        }
        var failures = WorkflowRunner.Validate(_root);
        if (failures.Count > 0)
        {
            FinishWithError(string.Join(Environment.NewLine, failures));
            return;
        }

        _buildCancellation = new CancellationTokenSource();
        CancelButton.IsVisible = true;
        var progress = new Progress<WorkflowProgress>(update =>
        {
            // Queued progress must not overwrite the final clearance notice.
            if (_buildCancellation is not null && update.Percent >= 0)
            {
                BuildProgress.Value = Math.Max(BuildProgress.Value, update.Percent);
                BuildStage.Text = update.Stage;
            }
            if (update.Line is not null)
            {
                LogBox.Text = (LogBox.Text ?? string.Empty) + update.Line + Environment.NewLine;
                LogBox.CaretIndex = LogBox.Text.Length;
            }
        });

        try
        {
            var carveraTransfer = UploadToCarveraBox.IsChecked == true
                ? new CarveraTransferOptions(CarveraHostBox.Text!.Trim(), CarveraFolderBox.Text!.Trim())
                : null;
            var warning = await new WorkflowRunner(_root).RunAsync(
                _zipPath!, _projectPath!, carveraTransfer,
                Environment.GetEnvironmentVariable("CUTOUT_TOOL") ?? string.Empty,
                progress, _buildCancellation.Token);
            BuildTitle.Text = warning is null ? "Your PCB project is ready" : "Check clamp clearance";
            BuildStage.Text = carveraTransfer is null
                ? "FlatCAM project and Carvera machine files were created successfully."
                : "FlatCAM project, machine files, and Carvera work folder were created successfully.";
            if (warning is not null)
            {
                BuildStage.Text += Environment.NewLine + warning;
                BuildStage.Foreground = Brush("#925300");
            }
            BuildProgress.Value = 100;
            NextButton.Content = "Build another";
            NextButton.IsVisible = true;
            OpenFolderButton.IsVisible = true;
        }
        catch (OperationCanceledException)
        {
            FinishWithError("Build cancelled. The partially created project folder was left in place for inspection.");
        }
        catch (WorkflowException ex)
        {
            FinishWithError(ex.Message + Environment.NewLine + "See the build log for details.");
        }
        catch (Exception ex)
        {
            FinishWithError(ex.Message);
        }
        finally
        {
            CancelButton.IsVisible = false;
            _buildCancellation?.Dispose();
            _buildCancellation = null;
        }
    }

    private void FinishWithError(string message)
    {
        BuildTitle.Text = "The build could not finish";
        BuildStage.Text = message;
        BuildStage.Foreground = Brush("#B42318");
        NextButton.Content = "Start over";
        NextButton.IsVisible = true;
        if (_projectPath is not null && Directory.Exists(_projectPath)) OpenFolderButton.IsVisible = true;
    }

    private void Back_Click(object? sender, RoutedEventArgs e) => ShowPage(Math.Max(1, _page - 1));

    private void Cancel_Click(object? sender, RoutedEventArgs e) => _buildCancellation?.Cancel();

    private void OpenFolder_Click(object? sender, RoutedEventArgs e)
    {
        if (_projectPath is not null && Directory.Exists(_projectPath))
            DesktopShell.OpenFolder(_projectPath);
    }

    private void ProjectField_Changed(object? sender, TextChangedEventArgs e)
    {
        if (!_initialized) return;
        try { ProjectPathPreview.Text = "Project: " + Path.Combine(OutputFolderBox.Text ?? string.Empty, ProjectNameBox.Text ?? string.Empty); }
        catch { ProjectPathPreview.Text = string.Empty; }
        ProjectError.Text = string.Empty;
    }

    private void UploadToCarvera_Changed(object? sender, RoutedEventArgs e)
    {
        CarveraOptionsPanel.IsVisible = UploadToCarveraBox.IsChecked == true;
    }

    private void ShowPage(int page)
    {
        _page = page;
        GerberPage.IsVisible = page == 1;
        ProjectPage.IsVisible = page == 2;
        BuildPage.IsVisible = page == 3;
        BackButton.IsVisible = page == 2;
        NextButton.Content = page == 2 ? "Build project" : "Next";
        NextButton.IsVisible = page != 3;
        StepOneBadge.Background = BadgeBrush(page >= 1);
        StepTwoBadge.Background = BadgeBrush(page >= 2);
        StepThreeBadge.Background = BadgeBrush(page >= 3);
    }

    private static IBrush Brush(string hex) => new SolidColorBrush(Color.Parse(hex));

    private static IBrush BadgeBrush(bool active) => Brush(active ? "#087F5B" : "#344057");

    private void ResetWizard()
    {
        BuildTitle.Text = "Building your PCB project";
        BuildStage.Text = "Checking the toolchain…";
        BuildStage.Foreground = Brush("#657084");
        BuildProgress.Value = 0;
        LogBox.Text = string.Empty;
        OpenFolderButton.IsVisible = false;
        ShowPage(1);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        _buildCancellation?.Cancel();
        _previewCancellation?.Cancel();
        base.OnClosing(e);
    }
}
