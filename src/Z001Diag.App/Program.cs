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
            var workspace = new Workspace(Locations.Resolve());
            var window = new Shell(workspace);
            desktop.MainWindow = window;
            // Stage 7 note 11: failures outside the UI thread are logged with their stack before the process ends.
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                if (e.ExceptionObject is Exception error) workspace.Log.Write(Event.Failed, error);
            };
            TaskScheduler.UnobservedTaskException += (_, e) =>
            {
                workspace.Log.Write(Event.Failed, e.Exception);
                e.SetObserved();
            };
            Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                e.Handled = true;
                window.Failure(e.Exception);
            };
        }
        base.OnFrameworkInitializationCompleted();
    }
}
