using System.Windows;
using System.Windows.Controls;
using Amethyst.Core.Elevation;
using Amethyst.Core.Gpu;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Tweaks;

namespace Amethyst.App.Pages;

/// <summary>NVIDIA's drivers for this PC, as last asked. Shared by the Driver Center and the Builder, and never asked unprompted.</summary>
internal static class DriverLookup
{
    public static List<DriverRelease>? Releases { get; private set; }
    public static DriverChoice? Suggested { get; private set; }
    public static DriverRelease? Latest { get; private set; }
    public static DateTime Checked { get; private set; }
    /// <summary>What the download server said about each address it was asked about.</summary>
    public static Dictionary<string, (bool Available, long? Bytes, string Message)> Server { get; } = [];
    public static string? StudioProblem { get; private set; }
    /// <summary>The preferred release was listed, but its file isn't on the server.</summary>
    public static string? PreferredProblem { get; private set; }

    public static async Task FindAsync(string gpu, CancellationToken ct)
    {
        var ready = DriverSources.FindNvidiaAsync(gpu, studio: false, ct);
        var studio = DriverSources.FindNvidiaAsync(gpu, studio: true, ct);
        List<DriverRelease> list;
        try { list = [.. await ready]; }
        catch { _ = studio.ContinueWith(t => t.Exception, TaskScheduler.Default); throw; }
        StudioProblem = null;
        try { list.AddRange(await studio); }
        catch (Exception ex) when (!ct.IsCancellationRequested) { StudioProblem = ex.Message; Log.Warn("NVIDIA Studio drivers: " + ex.Message); }
        // NVIDIA's service takes longer the more it is asked for. Its whole history is only needed when the preferred version
        // isn't among the recent ones, to tell "older" from "not offered" and to find the nearest.
        if (list.All(r => r.Version != DriverPlan.PreferredNvidia)) list.AddRange(await DriverSources.FindNvidiaAsync(gpu, studio: false, ct, results: 100));
        // Both lists can hold the same file.
        list = list.DistinctBy(r => r.Url).ToList();
        Server.Clear();
        PreferredProblem = null;
        var choice = DriverPlan.Choose(list);
        // In a list isn't the same as downloadable: ask the server about what is going to be offered.
        for (var i = 0; i < 3 && choice.Release is { } r; i++)
        {
            var answer = await DriverSources.CheckAvailableAsync(r, ct);
            Server[r.Url] = answer;
            if (answer.Available || answer.Message.StartsWith("The download server", StringComparison.Ordinal)) break; // there, or no answer either way
            if (r.Version == DriverPlan.PreferredNvidia) PreferredProblem = answer.Message;
            list.Remove(r);
            choice = DriverPlan.Choose(list);
        }
        var latest = DriverPlan.Latest(list);
        if (latest != null && !Server.ContainsKey(latest.Url)) Server[latest.Url] = await DriverSources.CheckAvailableAsync(latest, ct);
        (Releases, Suggested, Latest, Checked) = (list, choice, latest, DateTime.Now);
    }
}

/// <summary>For the snapshot tool: whether a driver task is still going.</summary>
public static class DriverCheck { public static bool Running => TaskPanel.Busy; }

/// <summary>A panel that shows one running task: what it is doing, how far it is, Cancel while that is possible, and the results.</summary>
internal sealed class TaskPanel : StackPanel
{
    private readonly ProgressBar _bar = new() { Height = 3, Margin = new Thickness(0, 10, 0, 8), Maximum = 1 };
    private readonly TextBlock _title = new() { Foreground = Brushes2.Get("Text.Strong"), TextWrapping = TextWrapping.Wrap }, _text = new() { Foreground = Brushes2.Muted, FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _results = new();
    private readonly Button _cancel;
    private CancellationTokenSource? _source;

    /// <summary>One driver task at a time, whichever page started it.</summary>
    public static bool Busy { get; private set; }

    public TaskPanel()
    {
        Visibility = Visibility.Collapsed;
        Margin = new Thickness(0, 0, 0, Layout.SectionGap);
        _cancel = new Button { Style = (Style)Application.Current.Resources["Link"], Content = "Cancel", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
        _cancel.Click += (_, _) => { _source?.Cancel(); _cancel.IsEnabled = false; Report("Stopping…"); };
        var sp = new StackPanel { Margin = new Thickness(16, 12, 16, 12) };
        foreach (var e in new UIElement[] { _title, _bar, _text, _results, _cancel }) sp.Children.Add(e);
        Children.Add(Layout.Panel(sp));
    }

    public void Report(string text, double? fraction = null)
    {
        _text.Text = text;
        _bar.IsIndeterminate = fraction == null;
        if (fraction is { } f) _bar.Value = f;
    }

    public IProgress<JobProgress> Progress => new Progress<JobProgress>(p => { if (Busy) Report(p.Step ?? "", p.Total > 0 ? (double)p.Done / p.Total : null); });

    /// <summary>From here on the task runs to its end.</summary>
    public void NoCancel() => _cancel.Visibility = Visibility.Collapsed;

    public void Result(TweakResult r)
    {
        var t = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Margin = new Thickness(0, 6, 0, 0) };
        t.Inlines.Add(new System.Windows.Documents.Run(r.Success ? "Done  " : "Failed  ") { Foreground = r.Success ? Brushes2.Ok : Brushes2.Bad });
        t.Inlines.Add(new System.Windows.Documents.Run(r.Name) { Foreground = Brushes2.Get("Text.Strong") });
        t.Inlines.Add(new System.Windows.Documents.Run("  " + r.Message) { Foreground = Brushes2.Get("Text.Soft") });
        _results.Children.Add(t);
    }

    /// <summary>Runs a task. It returns the closing line; null means it was called off. Errors end up in the panel and the history.</summary>
    public async Task RunAsync(string title, Func<CancellationToken, Task<string?>> run)
    {
        if (Busy || GpuDebloater.IsBusy()) { Dialog.Show(Window.GetWindow(this), "Another driver task is running", "Wait for it to finish, then try again."); return; }
        Busy = true;
        _source = new CancellationTokenSource();
        _title.Text = title;
        _results.Children.Clear();
        _cancel.Visibility = Visibility.Visible;
        _cancel.IsEnabled = true;
        Visibility = Visibility.Visible;
        Report("Starting…");
        BringIntoView();
        var (text, fraction) = ("", 0.0);
        try { (text, fraction) = await run(_source.Token) is { } done ? (done, 1) : ("Cancelled.", 0); }
        catch (OperationCanceledException) when (_source.IsCancellationRequested) { text = "Cancelled. Nothing was installed."; }
        catch (Exception ex)
        {
            Log.Error(title, ex);
            OperationHistory.Add(DriverFlow.Area, title, OperationOutcome.Failed, ex.Message);
            text = ex.Message;
            Result(new TweakResult("", title, false, "Nothing was installed."));
        }
        finally
        {
            Busy = false;
            _source.Dispose();
            _source = null;
            NoCancel();
            Report(text, fraction);
        }
    }
}

/// <summary>Steps both driver pages use.</summary>
internal static class DriverFlow
{
    public const string Area = "Driver Center";

    /// <summary>A release chosen in the Driver Center to be customized.</summary>
    public static DriverRelease? ForBuilder { get; set; }

    public static async Task<string> DownloadAsync(DriverRelease release, TaskPanel panel, CancellationToken ct)
    {
        var host = new Uri(release.Url).Host;
        panel.Report($"Connecting to {host}…");
        var file = await DriverPackages.DownloadAsync(release, new Progress<(long Done, long? Total)>(p =>
        {
            if (TaskPanel.Busy) panel.Report($"Downloading from {host}: {Maintenance.FormatBytes(p.Done)}" + (p.Total is { } t ? $" of {Maintenance.FormatBytes(t)}" : ""), p.Total is > 0 and var total ? (double)p.Done / total : null);
        }), ct);
        return file;
    }

    /// <summary>Confirms, then installs a prepared package. Null: the person said no.</summary>
    public static async Task<string?> InstallAsync(Window owner, TaskPanel panel, string folder, string version, IReadOnlyList<string> leftOut, InstallOptions options)
    {
        var now = GpuDetection.Adapters().FirstOrDefault(a => a.Vendor == GpuVendor.Nvidia) ?? throw new InvalidOperationException("There is no NVIDIA graphics card in this PC.");
        var step = DriverPlan.Compare(now.VendorDriverVersion, version);
        var older = step == DriverStep.Downgrade;
        List<string> notes =
        [
            $"Now: {now.DisplayVersion}. After: {version}{(older ? ", which is older" : step == DriverStep.Same ? ", the same version again" : "")}.",
            leftOut.Count == 0 ? "Everything in NVIDIA's package is offered to its installer." : "Left out: " + string.Join(", ", leftOut) + ".",
            options.Clean ? "Clean installation: NVIDIA's installer resets your driver settings and removes its old profiles." : "Your driver settings are kept. Parts that are already installed stay installed.",
            options.Backup ? "The current display driver is backed up first. If that fails, nothing is installed." : "The current driver is not backed up.",
            options.ShowSetup ? "NVIDIA's installer opens; finish the installation there." : "NVIDIA's installer runs without windows. The screen can go black for a moment.",
            "Close games first. Amethyst doesn't restart Windows by itself.",
        ];
        if (!Dialog.Confirm(owner, $"Replace the graphics driver with {version}?", "Windows asks for administrator permission. Afterwards Amethyst checks which version Windows reports.", "Install", DialogKind.Warning, notes,
                acknowledge: older ? $"I want to go back from {now.VendorDriverVersion} to the older {version}" : null)) return null;
        panel.NoCancel();
        return await RunJobAsync(owner, panel, new GpuDriverInstallJob
        {
            Title = $"Install NVIDIA driver {version}", Vendor = GpuVendor.Nvidia, PackageFolder = folder, Version = version, Clean = options.Clean, AllowDowngrade = older, Backup = options.Backup, ShowSetup = options.ShowSetup,
        }, restorePoint: true);
    }

    public static async Task<string?> RunJobAsync(Window owner, TaskPanel panel, OperationJob job, bool restorePoint)
    {
        panel.NoCancel();
        panel.Report("Waiting for administrator permission…");
        var result = await Jobs.RunAsync(owner, job, needsAdmin: true, wantsRestorePoint: restorePoint, panel.Progress);
        if (result == null) return null;
        foreach (var r in result.Results) panel.Result(r);
        if (result.Error != null) panel.Result(new TweakResult("", job.Title, false, result.Error));
        OperationHistory.Add(Area, job.Title, result.AllSucceeded ? OperationOutcome.Success : result.Results.Any(r => r.Success) ? OperationOutcome.Partial : OperationOutcome.Failed, result.Error ?? string.Join(" ", result.Results.Select(r => r.Message)));
        var restart = result.Results.Any(r => r.Message.Contains("restart", StringComparison.OrdinalIgnoreCase));
        return (result.AllSucceeded ? "Finished." : "Finished with problems.") + (restart ? " Restart Windows, then check the version here." : "");
    }
}

/// <summary>How NVIDIA's installer is run.</summary>
internal sealed class InstallOptions
{
    public bool Clean { get; private set; }
    public bool Backup { get; private set; } = true;
    public bool ShowSetup { get; private set; }

    public UIElement View()
    {
        var sp = new StackPanel { Margin = new Thickness(16, 10, 16, 10) };
        void Add(string text, string help, bool value, Action<bool> set)
        {
            var label = new StackPanel();
            label.Children.Add(new TextBlock { Text = text, Foreground = Brushes2.Get("Text"), TextWrapping = TextWrapping.Wrap });
            label.Children.Add(new TextBlock { Text = help, Foreground = Brushes2.Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            var c = new CheckBox { IsChecked = value, Content = label, Margin = new Thickness(0, 5, 0, 5) };
            System.Windows.Automation.AutomationProperties.SetName(c, text);
            c.Click += (_, _) => set(c.IsChecked == true);
            sp.Children.Add(c);
        }
        Add("Back up the current display driver first", "Needed to roll back from here. Takes about 3 GB.", Backup, v => Backup = v);
        Add("Clean installation", "NVIDIA's own option: resets driver settings and profiles, and removes parts the new package doesn't have.", Clean, v => Clean = v);
        Add("Show NVIDIA's installer", "You click through its windows yourself. Otherwise it runs without them.", ShowSetup, v => ShowSetup = v);
        return Layout.Panel(sp);
    }
}
