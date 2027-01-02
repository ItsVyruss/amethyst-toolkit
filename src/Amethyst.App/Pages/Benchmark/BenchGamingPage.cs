using System.Windows;
using System.Windows.Controls;
using Amethyst.Core;
using Amethyst.Core.Benchmark;
using Microsoft.Win32;

namespace Amethyst.App.Pages.Benchmark;

/// <summary>Frame times of real games: recorded with PresentMon, or read from a file another program made.</summary>
public sealed class BenchGamingPage : BenchPage
{
    private static int _seconds = 60, _delay = 10;
    private static RunningGame? _game;
    private static List<RunningGame> _programs = [];

    public BenchGamingPage(MainWindow main) : base(main, "Gaming Benchmark", "Frame rates and frame times of a real game while you play it. Play the same scene the same way each time, or use the game's own benchmark scene.")
    {
        Actions.Children.Add(Layout.Button("Import a capture", "Secondary", async (_, _) => await ImportAsync(), "CSV from PresentMon, CapFrameX, OCAT or FrameView, or a CapFrameX JSON record"));
        Loaded += async (_, _) => await ReadProgramsAsync();
    }

    private async Task ReadProgramsAsync()
    {
        if (AppSettings.Current.PresentMonPath.Length == 0) return;
        _programs = await Task.Run(PresentMonCapture.Programs);
        _game = _programs.FirstOrDefault(p => p.ProcessId == _game?.ProcessId);
        Refresh();
    }

    protected override void Build(StackPanel body, List<BenchSession> sessions)
    {
        body.Children.Add(Layout.Section("Record a game", 0));
        body.Children.Add(Layout.Panel(Recorder(), new Thickness(16, 14, 16, 4)));
        body.Children.Add(Layout.Section("Captures"));
        var mine = sessions.SelectMany(s => s.Results.Where(r => r.Category == BenchCategory.Gaming).Select(r => (Session: s, Result: r))).ToList();
        if (mine.Count == 0) { body.Children.Add(Layout.Empty("No captures yet. Record a game above, or import a file from PresentMon, CapFrameX, OCAT or FrameView.", "\uE7FC")); return; }
        var rows = new StackPanel();
        for (var i = 0; i < mine.Count; i++)
        {
            var (s, r) = mine[i];
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = s.Name, Foreground = Brushes2.Get("Text.Strong"), TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(Layout.Muted($"{r.Title}, {s.Started:g}", 12.5));
            text.Children.Add(new TextBlock { Text = BenchUi.Brief(r), Foreground = Brushes2.Accent, FontSize = 12.5, Margin = new Thickness(0, 4, 0, 0) });
            var side = new StackPanel { Orientation = Orientation.Horizontal };
            if (r.FramesFile is { } file) side.Children.Add(Layout.Button("Export frames", "Ghost", (_, _) => { if (BenchStore.LoadFrames(file) is { } ms) BenchUi.SaveFile(Main, $"{r.Title} {s.Started:yyyy-MM-dd HH-mm}.csv", BenchUi.CsvFilter, () => BenchExport.FramesCsv(ms)); }));
            rows.Children.Add(Layout.Expandable(text, side, () => BenchUi.Result(r), s.Name, i == mine.Count - 1, open: i == 0));
        }
        body.Children.Add(Layout.Panel(rows));
    }

    private StackPanel Recorder()
    {
        var sp = new StackPanel();
        var path = AppSettings.Current.PresentMonPath;
        if (path.Length == 0 || !System.IO.File.Exists(path))
        {
            var about = Layout.Muted("Recording uses PresentMon, Intel's free and open-source tool, which reads the frame times Windows itself keeps and puts nothing into the game. It isn't part of Amethyst. Download the console program (PresentMon-…-x64.exe) from its GitHub page, then choose the file here. Amethyst checks that it is signed by Intel before running it.");
            about.Margin = new Thickness(0, 0, 0, 12);
            sp.Children.Add(about);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-8, 0, 0, 12) };
            buttons.Children.Add(Layout.Button("Choose PresentMon", "Primary", (_, _) => Choose()));
            buttons.Children.Add(Layout.Button("Open its download page", "Secondary", (_, _) => Native.Open(PresentMonCapture.Website)));
            sp.Children.Add(buttons);
            return sp;
        }
        var options = new WrapPanel();
        var refresh = Layout.Button("Refresh", "Ghost", async (_, _) => await ReadProgramsAsync());
        var pick = new StackPanel { Orientation = Orientation.Horizontal };
        pick.Children.Add(BenchUi.Pick("Game", _programs.Select(p => ($"{p.Title} ({p.Name})", p)), _game!, v => _game = v, 360));
        pick.Children.Add(refresh);
        options.Children.Add(BenchUi.Labelled("Game (start it first)", pick));
        options.Children.Add(BenchUi.Labelled("Record for", BenchUi.Pick("Record for", [("30 seconds", 30), ("1 minute", 60), ("2 minutes", 120), ("5 minutes", 300), ("10 minutes", 600)], _seconds, v => _seconds = v, 120)));
        options.Children.Add(BenchUi.Labelled("Start after", BenchUi.Pick("Start after", [("5 seconds", 5), ("10 seconds", 10), ("20 seconds", 20), ("30 seconds", 30)], _delay, v => _delay = v, 120)));
        options.Children.Add(BenchUi.Labelled(" ", Layout.Button("Record", "Primary", async (_, _) => await RecordAsync())));
        sp.Children.Add(options);
        var note = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        note.Children.Add(Layout.Muted(PresentMonCapture.NeedsAdmin ? "Windows asks for administrator rights each time, as it lets only administrators and members of Performance Log Users see frame times." : "Your account may see frame times, so no administrator prompt is needed.", 12.5));
        note.Children.Add(new Border { Width = 12 });
        note.Children.Add(BenchUi.Link("Choose another PresentMon", Choose));
        sp.Children.Add(note);
        return sp;
    }

    private async void Choose()
    {
        var d = new OpenFileDialog { Filter = "PresentMon (*.exe)|*.exe", Title = "Choose PresentMon" };
        if (d.ShowDialog(Main) != true) return;
        var check = await Task.Run(() => Amethyst.Core.Gpu.Authenticode.Verify(d.FileName, PresentMonCapture.Signer));
        if (!check.Valid) { Dialog.Show(Main, "This file can't be used", check.Message + "\n\nYou can still record with PresentMon or another program yourself and import its file.", DialogKind.Warning); return; }
        AppSettings.Current.PresentMonPath = d.FileName;
        AppSettings.Current.Save();
        await ReadProgramsAsync();
    }

    private async Task RecordAsync()
    {
        if (_game is not { } game) { Dialog.Show(Main, "Choose a game", "Start the game, press Refresh and choose it from the list."); return; }
        var (seconds, delay) = (_seconds, _delay);
        await BenchHost.CaptureAsync(Main, "Recording " + game.Title, $"{game.Title}, {DateTime.Now:g}", seconds, ct => PresentMonCapture.RecordAsync(AppSettings.Current.PresentMonPath, game, seconds, delay, ct), recordedHere: true);
    }

    private async Task ImportAsync()
    {
        var d = new OpenFileDialog { Filter = "Captures (*.csv;*.json)|*.csv;*.json", Title = "Import a capture", Multiselect = true };
        if (d.ShowDialog(Main) != true) return;
        foreach (var f in d.FileNames)
            await BenchHost.CaptureAsync(Main, "Importing", System.IO.Path.GetFileNameWithoutExtension(f), int.MaxValue, _ => Task.Run(() => CaptureFile.Read(f)), recordedHere: false);
    }
}
