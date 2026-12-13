using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using Z001Diag.Storage;

namespace Z001Diag.App;

public sealed class Desktop : Application
{
    [STAThread]
    public static void Main(string[] args) => AppBuilder.Configure<Desktop>()
        .UsePlatformDetect().WithInterFont().StartWithClassicDesktopLifetime(args);
    public override void Initialize() => Styles.Add(new FluentTheme());
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new Shell(new Workspace(Locations.Resolve()));
            desktop.MainWindow = window;
            Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                e.Handled = true;
                window.Failure(e.Exception);
            };
        }
        base.OnFrameworkInitializationCompleted();
    }
}
