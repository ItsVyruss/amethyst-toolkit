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

        AppDomain.CurrentDomain.UnhandledException += (_, ev) => Log.Error("Unhandled", ev.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, ev) => { Log.Error("Unobserved task", ev.Exception); ev.SetObserved(); };

        // One benchmark test in a process of its own, no window.
        if (args is [Amethyst.Core.Benchmark.BenchProcess.Argument])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Shutdown(await Task.Factory.StartNew(Amethyst.Core.Benchmark.BenchProcess.WorkerMain, TaskCreationOptions.LongRunning));
            return;
        }

        // Elevated worker: run one job and exit, no window.
        if (args.Length is 2 or 4 && args[0] == "--worker")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var hash = args.Length == 4 && args[2] == "--sha256" ? args[3] : null;
            var code = await Elevated.WorkerMainAsync(args[1], hash);
            Shutdown(code);
            return;
        }

        // Portable update hand-off: the new exe copies itself over the old install and relaunches.
        if (args.Length >= 1 && args[0] == "--finish-update")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            string? Arg(string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
            if (int.TryParse(Arg("--pid"), out var pid) && Arg("--source") is { } source && Arg("--target") is { } target)
                Shutdown(AppUpdater.FinishPortableUpdate(pid, source, target));
            else
            {
                Log.Error("--finish-update was started with incomplete arguments: " + string.Join(" ", args));
                Shutdown(2);
            }
            return;
        }

        DispatcherUnhandledException += OnUnhandled;

        var settings = Amethyst.Core.AppSettings.Current;
        Log.Detailed = settings.DetailedLog;
        Log.Prune(settings.LogDays);
        ApplyTheme(settings.Theme);
        Log.Info($"Amethyst Toolkit {Amethyst.Core.AppInfo.Version} starting (elevated={Admin.IsElevated}, portable={AppPaths.IsPortable}, data={AppPaths.DataRoot})");
        // Not needed for the window, so it doesn't wait for this.
        _ = Task.Run(() => { AppUpdater.CleanStaging(); Elevated.CleanJobs(); });
        StartupFiles = args.Where(a => File.Exists(a) && (a.EndsWith(".apbx", StringComparison.OrdinalIgnoreCase) || a.EndsWith(".nip", StringComparison.OrdinalIgnoreCase))).Select(Path.GetFullPath).ToArray();
        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }

    /// <summary>
    /// Loads the surface colours of a theme and then the styles built on them. Styles keep the colours they were
    /// loaded with, so this runs before the first window opens.
    /// </summary>
    public static void ApplyTheme(string theme)
    {
        if (theme != "black") return; // App.xaml already loads the standard one
        var dictionaries = Current.Resources.MergedDictionaries;
        dictionaries.Clear();
        foreach (var file in new[] { "ColorsBlack.xaml", "Theme.xaml" }) dictionaries.Add(new ResourceDictionary { Source = new Uri($"/{typeof(App).Assembly.GetName().Name};component/{file}", UriKind.Relative) });
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled UI exception", e.Exception);
        e.Handled = true;
        // Something that fails again and again (while drawing, on a timer) would otherwise pile up windows.
        if (_showingError) return;
        _showingError = true;
        try { Dialog.Show(Current.MainWindow, "Something went wrong", e.Exception.Message + "\n\nDetails were written to the log.", DialogKind.Error); }
        catch (Exception ex) { Log.Error("The error message couldn't be shown", ex); }
        finally { _showingError = false; }
    }

    private static bool _showingError;

    public static string LogFolder => Path.GetDirectoryName(Log.CurrentFile)!;
}
