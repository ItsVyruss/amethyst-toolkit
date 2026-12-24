using System.IO;
using System.Windows;
using System.Windows.Controls;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.SystemInfo;
using Microsoft.Win32;

namespace Amethyst.App.Pages;

/// <summary>Hardware and Windows details, with copy and export for support posts.</summary>
public sealed class SystemInfoPage : UserControl
{
    private readonly MainWindow _main;
    private SystemReport? _report;

    public SystemInfoPage(MainWindow main)
    {
        _main = main;
        var (root, body, actions) = Layout.Page("System Information", "Hardware and Windows details, read when you open this page. Copies and exports leave out your PC's name, serial numbers and addresses, so they are safe to post.");
        var copy = Layout.Button("Copy", "Secondary", (_, _) => { if (_report != null && ClipboardText.Copy(_main, _report.ToText())) _main.Toast("System report copied."); }, "Copy everything as text, for example for a support post", "\uE8C8");
        var export = Layout.Button("Export…", "Primary", (_, _) => Export(), "Save as a text or JSON file");
        copy.IsEnabled = export.IsEnabled = false;
        actions.Children.Add(copy);
        actions.Children.Add(export);
        Content = root;
        body.Children.Add(Layout.Empty("Reading this PC…", "\uE895"));
        Loaded += async (_, _) =>
        {
            if (_report != null) return;
            try { _report = await Task.Run(SystemReport.Read); }
            catch (Exception ex)
            {
                Log.Error("System report", ex);
                body.Children.Clear();
                body.Children.Add(Layout.Notice("This PC's details couldn't be read. " + ex.Message, Tone.Bad));
                return;
            }
            body.Children.Clear();
            foreach (var s in _report.Sections)
            {
                body.Children.Add(Layout.Section(s.Title, body.Children.Count == 0 ? 0 : Layout.SectionGap));
                body.Children.Add(Layout.Facts(s.Rows.Select(r => (r.Label, r.Value)), 150));
            }
            copy.IsEnabled = export.IsEnabled = true;
        };
    }

    private void Export()
    {
        if (_report == null) return;
        var d = new SaveFileDialog { Title = "Export system report", Filter = "Text file (*.txt)|*.txt|JSON file (*.json)|*.json", FileName = $"System report {_report.Taken:yyyy-MM-dd}" };
        if (d.ShowDialog(_main) != true) return;
        try
        {
            File.WriteAllText(d.FileName, d.FileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? _report.ToJson() : _report.ToText());
            _main.Toast($"Saved {Path.GetFileName(d.FileName)}.");
        }
        catch (Exception ex) { Dialog.Show(_main, "The report couldn't be saved", ex.Message, DialogKind.Error); }
    }
}
