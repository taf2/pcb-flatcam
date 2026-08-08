using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using System.IO;

namespace PcbCam.Avalonia;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // A ZIP passed on the command line (or dropped on the executable) opens straight into the preview.
            var zip = desktop.Args?.FirstOrDefault(argument =>
                argument.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && File.Exists(argument));
            desktop.MainWindow = new MainWindow(zip);
        }

        base.OnFrameworkInitializationCompleted();
    }
}