using System.IO;
using System.Windows;
using System.Windows.Threading;
using Amethyst.Core.Elevation;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Updates;

namespace Amethyst.App;

public partial class App : Application
{
    /// <summary>.apbx and .nip files passed on the command line ("Open with"), imported once the window is up.</summary>
    public static string[] StartupFiles { get; private set; } = [];

    protected override async void OnStartup(StartupEventArgs e)
    {
        var args = e.Args;

        // Elevated worker: run one job and exit, no window.
        if (args.Length == 2 && args[0] == "--worker")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var code = await Elevated.WorkerMainAsync(args[1]);
            Shutdown(code);
            return;
        }

        // Portable update hand-off: the new exe copies itself over the old install and relaunches.
        if (args.Length >= 1 && args[0] == "--finish-update")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            string Arg(string name) => args[Array.IndexOf(args, name) + 1];
            Shutdown(AppUpdater.FinishPortableUpdate(int.Parse(Arg("--pid")), Arg("--source"), Arg("--target")));
            return;
        }

        DispatcherUnhandledException += OnUnhandled;
        AppDomain.CurrentDomain.UnhandledException += (_, ev) => Log.Error("Unhandled", ev.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, ev) => { Log.Error("Unobserved task", ev.Exception); ev.SetObserved(); };

        Log.Info($"Amethyst Toolkit {Amethyst.Core.AppInfo.Version} starting (elevated={Admin.IsElevated}, portable={AppPaths.IsPortable}, data={AppPaths.DataRoot})");
        AppUpdater.CleanStaging();
        StartupFiles = args.Where(a => File.Exists(a) && (a.EndsWith(".apbx", StringComparison.OrdinalIgnoreCase) || a.EndsWith(".nip", StringComparison.OrdinalIgnoreCase))).Select(Path.GetFullPath).ToArray();
        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled UI exception", e.Exception);
        Dialog.Show(Current.MainWindow, "Something went wrong", e.Exception.Message + "\n\nDetails were written to the log.", DialogKind.Error);
        e.Handled = true;
    }

    public static string LogFolder => Path.GetDirectoryName(Log.CurrentFile)!;
}
