using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Amethyst.Core.Diagnostics;
using Amethyst.Core.Elevation;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Vrr;

namespace Amethyst.App.Pages;

/// <summary>
/// The NVIDIA driver's variable refresh settings: what they are now, what a change would do, and every change so far.
/// Choices collect in a plan and are written only from the review, by the elevated worker, after a backup.
/// </summary>
public sealed class GsyncPage : UserControl
{
    public const string PageTitle = "G-SYNC & VRR";

    private static readonly (string Key, string Label, string Tip)[] Sections =
    [
        ("overview", "Overview", "The card, its driver, the displays and what has been changed"),
        ("lfc", "LFC / Frame Doubling", "When each frame is shown more than once"),
        ("smoothing", "Smoothing & Flicker", "How uneven frame times are evened out"),
        ("behavior", "VRR Behavior", "When VRR is active, how displays are found, and refresh limits"),
        ("cursor", "Cursor & Idle", "What the cursor does while a game delivers no frames"),
        ("experimental", "Experimental", "Settings whose effect is only partly understood"),
        ("backups", "Backups", "Every change, and the values from before it"),
    ];

    private readonly Window _main;
    private readonly IVrrSystem _sys;
    private readonly StackPanel _top = new(), _content = new();
    private readonly Border _bar = new();
    private readonly WrapPanel _chips;
    private VrrState? _state;
    private VrrPlan _plan = new(new Dictionary<string, VrrStored>());
    private string? _gpuId, _planDriver;
    private string _section = "overview";
    private bool _reviewing, _busy;
    private double _min = 48, _max = 240;
    private string _rangeSource = "";

    public GsyncPage(Window main, IVrrSystem? system = null)
    {
        _main = main;
        _sys = system ?? WindowsVrrSystem.Instance;
        var (root, body, actions) = Layout.Page(PageTitle,
            "Hidden NVIDIA driver settings for variable refresh: where frame doubling starts, smoothing, flicker and the cursor. NVIDIA doesn't document them. Every change is previewed and backed up first.");
        actions.Children.Add(Layout.Button("Read again", "Secondary", async (_, _) => await LoadAsync(), "Read the card, displays and settings again", "\uE72C"));
        _bar.Style = (Style)Application.Current.Resources["Panel"];
        _bar.Margin = new Thickness(Layout.Gutter, 8, Layout.Gutter, 14);
        _bar.Padding = new Thickness(16, 10, 16, 10);
        _bar.MaxWidth = Layout.MaxContent;
        _bar.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(_bar, Dock.Bottom);
        root.Children.Insert(1, _bar);
        _chips = Layout.Filters(Sections, Open);
        _chips.Margin = new Thickness(0, 14, 0, 12);
        _chips.Visibility = Visibility.Collapsed;
        body.Children.Add(_top);
        body.Children.Add(_chips);
        body.Children.Add(_content);
        Content = root;
        _top.Children.Add(Layout.Empty("Reading the graphics card, its driver and the displays…", "\uE7F4"));
        Loaded += async (_, _) => { if (_state == null) await LoadAsync(); };
    }

    private VrrGpuState? Gpu => _state?.Gpus.FirstOrDefault(g => g.Gpu.InstanceId == _gpuId);

    /// <summary>Shows one of the page's parts. Also used to open it at a given place.</summary>
    public void Open(string section)
    {
        // Opened from code: pick the chip, which comes back here.
        var chip = Array.FindIndex(Sections, x => x.Key == section);
        if (chip < 0) return;
        if (_chips.Children[chip] is RadioButton { IsChecked: not true } button) { button.IsChecked = true; return; }
        _section = section;
        _reviewing = false;
        if (_state != null) Render();
    }

    private async Task LoadAsync()
    {
        if (_busy) return;
        _busy = true;
        try { _state = await Task.Run(() => VrrState.Load(_sys)); }
        catch (Exception ex)
        {
            Log.Error("Reading the G-SYNC settings", ex);
            _top.Children.Clear();
            _content.Children.Clear();
            _top.Children.Add(Layout.Notice("The NVIDIA settings couldn't be read. " + ex.Message, Tone.Bad));
            return;
        }
        finally { _busy = false; }
        // Choices made before the re-read stay, unless the card, its driver or the value underneath changed.
        var (plan, id, driver) = (_plan, _gpuId, _planDriver);
        SelectGpu(Gpu?.Gpu.InstanceId ?? _state.Gpus.FirstOrDefault(g => g.Displays.Any(d => d.Primary))?.Gpu.InstanceId ?? _state.Gpus.FirstOrDefault()?.Gpu.InstanceId);
        if (id == _gpuId && driver == _planDriver) _plan.TakeOver(plan);
        Render();
    }

    private void SelectGpu(string? id)
    {
        _gpuId = id;
        _plan = new(Gpu?.Values ?? new Dictionary<string, VrrStored>());
        _planDriver = Gpu?.Gpu.DriverVersion;
        _reviewing = false;
        var display = Gpu?.Displays.OrderByDescending(d => d.Primary).FirstOrDefault(d => d.MaxHz > 0);
        if (display == null) { (_min, _max, _rangeSource) = (48, 240, "No display was found on this card, so these are examples. Enter your display's range."); return; }
        _max = Math.Max(display.MaxHz, 1);
        _min = display.MinHz ?? 48;
        _rangeSource = display.MinHz != null
            ? $"From {display.Name}: the highest rate Windows offers, and the minimum from {display.MinHzSource}. The real VRR range can differ; your display's manual or menu has it."
            : $"The maximum is from {display.Name}. It doesn't report a minimum, so 48 Hz is an assumption. Enter the one from its manual.";
    }

    private static TextBlock Text(string text, string brush = "Text", double size = 13, bool strong = false) => new()
    {
        Text = text, Foreground = Brushes2.Get(brush), FontSize = size, TextWrapping = TextWrapping.Wrap,
        FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center,
    };

    // ---------- Frame ----------

    private void Render()
    {
        _top.Children.Clear();
        _content.Children.Clear();
        var gpu = Gpu;
        _chips.Visibility = gpu == null ? Visibility.Collapsed : Visibility.Visible;
        if (gpu == null)
        {
            _top.Children.Add(Layout.Empty("No NVIDIA graphics card was found. These settings belong to NVIDIA's driver, so there is nothing to change on AMD or Intel graphics.", "\uE7F4"));
            _bar.Visibility = Visibility.Collapsed;
            return;
        }
        RenderTop(gpu);
        if (_reviewing) RenderReview(gpu);
        else switch (_section)
        {
            case "overview": RenderOverview(gpu); break;
            case "lfc": RenderLfc(gpu); break;
            case "smoothing": RenderSettings(gpu, VrrSection.Smoothing, "Flicker on variable refresh displays mostly comes from uneven frame times. Smoothing trades a little latency for steadier brightness."); break;
            case "behavior": RenderSettings(gpu, VrrSection.Behavior, "These apply to every display on this card."); break;
            case "cursor": RenderSettings(gpu, VrrSection.Cursor, "With variable refresh the screen waits for the game. These decide what happens when no frame comes, as in menus and loading screens."); break;
            case "experimental":
                _content.Children.Add(Layout.Notice("What these do is only partly understood, and most displays gain nothing from them. Change one at a time, and go back if anything looks wrong.", Tone.Warn));
                RenderSettings(gpu, VrrSection.Experimental, null);
                break;
            default: RenderBackups(gpu); break;
        }
        RenderBar();
    }

    private void RenderTop(VrrGpuState gpu)
    {
        var g = gpu.Gpu;
        var head = new DockPanel { Margin = new Thickness(16, 12, 16, 12) };
        var (label, tone) = g.Problem != null || !g.Running ? ("Can't be changed", Tone.Bad)
            : gpu.Compatibility.IsAnalysedDriver ? ("Confirmed driver", Tone.Ok)
            : gpu.CanChange ? ("Untested driver", Tone.Warn) : ("Unsupported driver", Tone.Bad);
        var pill = Layout.Pill(label, tone, gpu.Compatibility.Summary);
        pill.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(pill, Dock.Right);
        head.Children.Add(pill);
        if (_state!.Gpus.Count > 1)
        {
            var pick = new ComboBox { Width = 330, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(pick, "Graphics card to configure");
            foreach (var x in _state.Gpus) pick.Items.Add(new ComboBoxItem { Content = $"{x.Gpu.Name}  ·  {x.Gpu.Location}  ·  {x.Gpu.KeyNumber}", Tag = x.Gpu.InstanceId, IsSelected = x == gpu });
            pick.SelectionChanged += (_, _) =>
            {
                if (pick.SelectedItem is not ComboBoxItem { Tag: string id } || id == _gpuId) return;
                if (!_plan.IsEmpty && !Dialog.Confirm(_main, "Switch to the other card?", "Your choices for this card haven't been applied and will be dropped.", "Switch")) { Render(); return; }
                SelectGpu(id);
                Render();
            };
            DockPanel.SetDock(pick, Dock.Right);
            head.Children.Add(pick);
        }
        var text = new StackPanel();
        text.Children.Add(Text(g.Name, "Text.Strong", 14, strong: true));
        text.Children.Add(Text($"Driver {g.DriverVersion ?? "unknown"}  ·  {(gpu.Displays.Count == 1 ? gpu.Displays[0].Name : $"{gpu.Displays.Count} displays")}  ·  adapter key {g.KeyNumber}", "Text.Muted", 12.5));
        head.Children.Add(text);
        _top.Children.Add(Layout.Panel(head));

        void Note(string message, Tone t, UIElement? action = null)
        {
            var n = Layout.Notice(message, t, action);
            n.Margin = new Thickness(0, 8, 0, 0);
            _top.Children.Add(n);
        }
        if (g.Problem != null) Note(g.Problem, Tone.Bad);
        else if (!g.Running) Note("Windows reports a problem with this card or has it turned off. Earlier values can be restored from Backups.", Tone.Bad);
        else if (!gpu.Compatibility.IsAnalysedDriver) Note(gpu.Compatibility.Summary, gpu.CanChange ? Tone.Warn : Tone.Bad);
        if (gpu.PreviousDriver != null && g.DriverVersion != null)
        {
            var gone = gpu.Tracked.Count(t => !t.InPlace);
            Note($"The driver changed from {gpu.PreviousDriver} to {g.DriverVersion}, so every setting was checked again."
                 + (gone > 0 ? $" {gone} of the values Amethyst set {(gone == 1 ? "is" : "are")} no longer in place; Overview lists them." : ""), Tone.Neutral,
                Layout.Button("Got it", "Ghost", (_, _) => Try("The note couldn't be saved", () => { VrrStore.AcknowledgeDriver(g.InstanceId, g.DriverVersion); _ = LoadAsync(); })));
        }
        if (gpu.RestartPending) Note("Changed values are saved, but the driver only reads them when it starts. Restart the PC (Shut down isn't enough with Fast Startup), or restart the driver now.", Tone.Warn,
            Layout.Button("Restart driver…", "Secondary", async (_, _) => await RestartAsync(gpu)));
        if (_state.HistoryProblem != null) Note("The change history couldn't be read: " + _state.HistoryProblem, Tone.Bad);
    }

    private void Try(string what, Action action)
    {
        try { action(); }
        catch (Exception ex) { Log.Error(what, ex); Dialog.Show(_main, what, ex.Message, DialogKind.Error); }
    }

    private void RenderBar()
    {
        var count = _plan.Count;
        _bar.Visibility = count > 0 && !_reviewing ? Visibility.Visible : Visibility.Collapsed;
        if (_bar.Visibility != Visibility.Visible) { _bar.Child = null; return; }
        var d = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(Layout.Button("Discard", "Ghost", (_, _) => { _plan.Clear(); Render(); }));
        buttons.Children.Add(Layout.Button("Review changes", "Primary", (_, _) => { _reviewing = true; Render(); }));
        DockPanel.SetDock(buttons, Dock.Right);
        d.Children.Add(buttons);
        d.Children.Add(Text($"{count} change{(count == 1 ? "" : "s")} chosen. Nothing has been written yet."));
        _bar.Child = d;
    }

    // ---------- Overview ----------

    private void RenderOverview(VrrGpuState gpu)
    {
        var g = gpu.Gpu;
        _content.Children.Add(Layout.Section("Graphics card", 8));
        _content.Children.Add(Layout.Facts(
        [
            ("Card", g.Name), ("Driver", g.DriverVersion ?? "Couldn't be read"),
            ("Adapter key", g.KeyPath), ("Identified by", g.ConfirmedByNvapi ? "Windows, confirmed by the NVIDIA driver" : "Windows only; the NVIDIA driver didn't confirm the card's place"),
            ("Location", g.Location), ("Settings known", $"{gpu.Compatibility.Recognised} of {VrrCatalog.ValueNames.Count} are in this driver"),
        ]));

        _content.Children.Add(Layout.Section("Displays on this card"));
        if (gpu.Displays.Count == 0) _content.Children.Add(Layout.Panel(new Border { Padding = new Thickness(16, 12, 16, 12), Child = Text("No active display is connected to this card. On laptops the screen is often driven by the processor's graphics, which these settings don't reach.", "Text.Muted") }));
        else
        {
            var table = new Table([2.4, 1.3, 1.5, 1.5, 1.8], "Display", "Connection", "Refresh rate", "Reported range", "G-SYNC / VRR");
            foreach (var d in gpu.Displays)
                table.Add(d.Name + (d.Primary ? " (primary)" : "") + (d.Width > 0 ? $"\n{d.Width} × {d.Height}" : ""), d.Connection, $"{d.CurrentHz:0.##} Hz now\n{d.MaxHz} Hz at most",
                    d.MinHz != null ? $"from {d.MinHz} Hz" : "Not reported", d.VrrText);
            _content.Children.Add(table.Panel());
            _content.Children.Add(Note("\"Available\" and \"Active\" are what the NVIDIA driver answers. Amethyst can't test how well a display handles variable refresh."));
        }
        if (_state!.OtherDisplays.Count > 0)
            _content.Children.Add(Note($"Not on an NVIDIA card, so not affected: {string.Join(", ", _state.OtherDisplays.Select(d => d.Name))}."));

        var set = VrrCatalog.All.Where(s => _plan.IsForeign(s) || !s.IsDefault(_plan.Current(s))).ToList();
        _content.Children.Add(Layout.Section("Settings that differ from NVIDIA's defaults"));
        if (set.Count == 0) _content.Children.Add(Layout.Panel(new Border { Padding = new Thickness(16, 12, 16, 12), Child = Text("None. The driver works with its own defaults.", "Text.Muted") }));
        else
        {
            var table = new Table([3, 2, 2], "Setting", "Now", "NVIDIA default");
            foreach (var s in set) table.Add(s.Title, _plan.IsForeign(s) ? "Not a number the driver reads" : s.Describe(_plan.Current(s)), s.DescribeDefault());
            _content.Children.Add(table.Panel());
        }

        if (gpu.Tracked.Count > 0)
        {
            _content.Children.Add(Layout.Section("Changed by Amethyst"));
            var table = new Table([2.4, 1.6, 1.6, 2.2], "Setting", "Before Amethyst", "Last set to", "Now");
            foreach (var t in gpu.Tracked) table.Add(VrrCatalog.TitleOf(t.Name), VrrCatalog.Describe(t.Name, t.Original), VrrCatalog.Describe(t.Name, t.LastSet),
                t.InPlace ? "In place" : VrrCatalog.Describe(t.Name, t.Now) + " (changed since, for example by a driver install)");
            _content.Children.Add(table.Panel());
        }

        var source = new Button { Content = "What these settings do was worked out by Orbmu2k (NVIDIA G-SYNC Tweaks) from driver " + VrrCatalog.AnalysedDriver, Style = (Style)FindResource("Link"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 18, 0, 0) };
        source.Click += (_, _) => Native.Open(VrrCatalog.SourceUrl);
        _content.Children.Add(source);
    }

    private static TextBlock Note(string text)
    {
        var t = Layout.Muted(text, 12);
        t.Margin = new Thickness(0, 8, 0, 0);
        return t;
    }

    // ---------- Settings ----------

    private void RenderSettings(VrrGpuState gpu, VrrSection section, string? intro)
    {
        if (intro != null) _content.Children.Add(Layout.Muted(intro));
        foreach (var group in VrrCatalog.All.Where(s => s.Section == section && s.Editor != VrrEditor.FrameSplit).GroupBy(s => s.Group))
        {
            _content.Children.Add(Layout.Section(group.Key, 18));
            var list = new StackPanel();
            var items = group.ToList();
            for (var i = 0; i < items.Count; i++) list.Children.Add(Row(gpu, items[i], i == items.Count - 1));
            _content.Children.Add(Layout.Panel(list));
        }
    }

    private static (string, Tone) RiskLabel(VrrRisk r) => r switch
    {
        VrrRisk.Normal => ("Normal", Tone.Neutral),
        VrrRisk.Caution => ("Use with care", Tone.Warn),
        _ => ("Experimental", Tone.Bad),
    };

    private bool CanEdit(VrrGpuState gpu, VrrSetting s) => gpu.CanChange && gpu.Compatibility.CanWrite(s.ValueName) && !_plan.IsForeign(s);

    private Border Row(VrrGpuState gpu, VrrSetting s, bool last)
    {
        var line = new TextBlock { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        var details = new Border();
        var reset = Layout.Button("Reset", "Ghost", (_, _) => { }, "Back to the driver's default");
        AutomationProperties.SetName(reset, $"Reset {s.Title} to the driver's default");
        var side = new StackPanel { Orientation = Orientation.Horizontal };
        var editor = new Border { VerticalAlignment = VerticalAlignment.Center };

        void Refresh()
        {
            string now = _plan.IsForeign(s) ? "Not a number the driver reads" : s.Describe(_plan.Current(s)), next = s.Describe(_plan.Proposed(s));
            var pending = _plan.IsPending(s);
            line.Text = pending ? $"{now}  →  {(now == next ? next + " (override removed)" : next)}" : $"{now}  ·  default {s.DescribeDefault()}";
            line.Foreground = pending ? Brushes2.Accent : Brushes2.Muted;
            // The stored value may be there and equal the default; removing it is still a reset.
            reset.Visibility = !_plan.IsForeign(s) && (_plan.Proposed(s) is not null && s.Mask == 0 || !s.IsDefault(_plan.Proposed(s))) ? Visibility.Visible : Visibility.Hidden;
            details.Child = Details(gpu, s);
            RenderBar();
        }
        void Rebuild() { editor.Child = Editor(gpu, s, Refresh); Refresh(); }
        reset.IsEnabled = gpu.Gpu.Problem == null;
        reset.Click += (_, _) => { _plan.Reset(s); Rebuild(); };

        var title = new WrapPanel();
        var name = Text(s.Title, "Text.Strong");
        name.Margin = new Thickness(0, 0, 10, 0);
        title.Children.Add(name);
        if (s.Risk != VrrRisk.Normal) { var (label, tone) = RiskLabel(s.Risk); title.Children.Add(Layout.Pill(label, tone, s.SideEffect)); }
        var support = gpu.Compatibility.Of(s.ValueName);
        if (support is VrrSupport.NotRecognised or VrrSupport.Unknown) title.Children.Add(Layout.Pill(VrrCompatibility.Label(support), Tone.Neutral));
        var summary = new StackPanel();
        summary.Children.Add(title);
        summary.Children.Add(line);
        side.Children.Add(reset);
        side.Children.Add(new FrameworkElement { Width = 10 });
        side.Children.Add(editor);
        Rebuild();
        return Layout.Expandable(summary, side, () => details, s.Title, last);
    }

    private UIElement Details(VrrGpuState gpu, VrrSetting s) => Layout.Detail(
    [
        ("What it does", s.Effect),
        ("Side effects", s.SideEffect),
        ("Now", s.Describe(_plan.Current(s))),
        ("Chosen", _plan.IsPending(s) ? s.Describe(_plan.Proposed(s)) : "No change"),
        ("Driver default", s.DescribeDefault()),
        ("Risk", RiskLabel(s.Risk).Item1),
        ("Compatibility", VrrCompatibility.Label(gpu.Compatibility.Of(s.ValueName))),
        ("Evidence", $"Confidence in the effect is {s.Confidence}, from an analysis of driver {VrrCatalog.AnalysedDriver}. NVIDIA doesn't document it."),
        ("Registry value", $"{s.ValueName}, now {(_plan.Current(s) is { } v ? $"0x{v:X}" : "not set")}"),
    ]);

    private UIElement Editor(VrrGpuState gpu, VrrSetting s, Action changed)
    {
        var enabled = CanEdit(gpu, s);
        void Choose(uint? value)
        {
            if (_plan.Set(s, value) is { } why) Dialog.Show(_main, "That value can't be used", why, DialogKind.Warning);
            changed();
        }
        switch (s.Editor)
        {
            case VrrEditor.Switch:
            {
                var box = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = s.IsOn(_plan.Proposed(s)) == true, IsEnabled = enabled };
                AutomationProperties.SetName(box, s.Title);
                box.Click += (_, _) => Choose(box.IsChecked == true ? s.On : 0);
                return box;
            }
            case VrrEditor.Choice:
            {
                var box = new ComboBox { Width = 210, IsEnabled = enabled };
                AutomationProperties.SetName(box, s.Title);
                var now = s.Effective(_plan.Proposed(s));
                foreach (var o in s.Options) box.Items.Add(new ComboBoxItem { Content = o.Label, Tag = o, IsSelected = o.Value == now });
                if (box.SelectedItem == null) box.Items.Add(new ComboBoxItem { Content = s.Describe(_plan.Proposed(s)), IsSelected = true });
                box.SelectionChanged += (_, _) => { if (box.SelectedItem is ComboBoxItem { Tag: VrrOption o }) Choose(o.Value); };
                return box;
            }
            default:
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                string Shown() => ((s.Effective(_plan.Proposed(s)) ?? 0) / (double)s.Scale).ToString("0.###", CultureInfo.CurrentCulture);
                var box = new TextBox { Width = 92, Text = Shown(), IsEnabled = enabled, ToolTip = $"{s.Min / (double)s.Scale:0.###} to {s.Max / (double)s.Scale:0.###} {s.Unit}".Trim() + ". Press Enter to set." };
                AutomationProperties.SetName(box, s.Title + (s.Unit.Length > 0 ? $", in {s.Unit}" : ""));
                void Commit()
                {
                    if (box.Text.Trim() == Shown()) return;
                    if (!double.TryParse(box.Text, NumberStyles.AllowDecimalPoint, CultureInfo.CurrentCulture, out var v) || v * s.Scale > uint.MaxValue)
                        Dialog.Show(_main, "That value can't be used", $"{s.Title} needs a number.", DialogKind.Warning);
                    else Choose((uint)Math.Round(v * s.Scale));
                    box.Text = Shown();
                }
                box.LostKeyboardFocus += (_, _) => Commit();
                box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); e.Handled = true; } };
                row.Children.Add(box);
                var unit = Text(s.Unit, "Text.Muted", 12.5);
                unit.Width = 44;
                unit.Margin = new Thickness(8, 0, 0, 0);
                row.Children.Add(unit);
                return row;
            }
        }
    }

    // ---------- Frame doubling ----------

    private void RenderLfc(VrrGpuState gpu)
    {
        var s = VrrCatalog.Find("lfc.mode");
        _content.Children.Add(Layout.Muted("When a game runs slower than the display's minimum refresh rate, the driver shows each frame twice or more. That is low framerate compensation (LFC). On fast displays NVIDIA's rule starts doing it well above the minimum, so a game around 60 fps can keep jumping between 60 and 120 Hz, which shows as flicker or stutter."));
        _content.Children.Add(Layout.Section("When frames are doubled", 18));

        var preview = new StackPanel();
        var panel = new StackPanel { Margin = new Thickness(16, 12, 16, 14) };
        var status = new TextBlock { FontSize = 12.5, Margin = new Thickness(0, 10, 0, 0), TextWrapping = TextWrapping.Wrap };
        var details = new Border { Margin = new Thickness(0, 10, 0, 0) };
        var enabled = CanEdit(gpu, s);
        var proposed = new FrameSplit(s.Effective(_plan.Proposed(s))!.Value);

        var hold = new Slider { Minimum = 0, Maximum = 100, Value = proposed.Hold, IsSnapToTickEnabled = true, TickFrequency = 1, Width = 360, HorizontalAlignment = HorizontalAlignment.Left, IsEnabled = enabled };
        AutomationProperties.SetName(hold, "Preference for the multiplier in use, in percent");
        var holdText = Text("", "Text.Strong", 12.5);
        holdText.Margin = new Thickness(14, 0, 0, 0);
        var custom = new StackPanel { Margin = new Thickness(26, 4, 0, 4) };
        var holdRow = new StackPanel { Orientation = Orientation.Horizontal };
        holdRow.Children.Add(hold);
        holdRow.Children.Add(holdText);
        custom.Children.Add(holdRow);
        custom.Children.Add(Layout.Muted("How strongly the driver prefers the multiplier it is already using. NVIDIA uses 15%. Higher switches less often, over a wider range of frame rates.", 12));

        void Refresh()
        {
            var next = new FrameSplit(s.Effective(_plan.Proposed(s))!.Value);
            holdText.Text = $"{(int)hold.Value}%";
            status.Text = _plan.IsForeign(s) ? "The registry holds something the driver doesn't read here, so Amethyst leaves it alone."
                : _plan.IsPending(s) ? $"{s.Describe(_plan.Current(s))}  →  {next.Describe()}" : $"Now: {next.Describe()}";
            status.Foreground = _plan.IsPending(s) ? Brushes2.Accent : Brushes2.Muted;
            details.Child = Details(gpu, s);
            RenderPreview(preview, new FrameSplit(s.Effective(_plan.Current(s))!.Value), next);
            RenderBar();
        }
        void Choose(FrameSplit f)
        {
            if (_plan.Set(s, f.Raw) is { } why) Dialog.Show(_main, "That value can't be used", why, DialogKind.Warning);
            Refresh();
        }
        var mode = proposed == FrameSplit.DriverDefault ? 0 : proposed == FrameSplit.LowestMultiplier ? 1 : 2;
        (string, string)[] modes =
        [
            ("NVIDIA default", "Picks the multiplier that lands nearest the middle of the display's range."),
            ("Lowest multiplier (recommended for this flicker)", "Shows each frame once until the frame rate drops below the display's minimum."),
            ("Custom", "NVIDIA's rule with a different preference for the multiplier in use."),
        ];
        for (var i = 0; i < modes.Length; i++)
        {
            var index = i;
            var label = new StackPanel();
            label.Children.Add(Text(modes[i].Item1, "Text.Strong"));
            label.Children.Add(Text(modes[i].Item2, "Text.Muted", 12.5));
            var rb = new RadioButton { GroupName = "lfc", IsChecked = i == mode, IsEnabled = enabled, Content = label, Margin = new Thickness(0, 5, 0, 5) };
            AutomationProperties.SetName(rb, modes[i].Item1);
            rb.Checked += (_, _) =>
            {
                custom.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
                // Half is a starting point to move from; at NVIDIA's own 15% "Custom" would be the default again.
                if (index == 2 && (int)hold.Value == FrameSplit.DriverDefault.Hold) hold.Value = 50;
                Choose(index switch { 0 => FrameSplit.DriverDefault, 1 => FrameSplit.LowestMultiplier, _ => FrameSplit.WithHold((int)hold.Value) });
            };
            panel.Children.Add(rb);
        }
        custom.Visibility = mode == 2 ? Visibility.Visible : Visibility.Collapsed;
        hold.ValueChanged += (_, _) => { if (custom.Visibility == Visibility.Visible) Choose(FrameSplit.WithHold((int)hold.Value)); };
        panel.Children.Add(custom);
        panel.Children.Add(status);
        var more = new System.Windows.Controls.Primitives.ToggleButton { Style = (Style)FindResource("DetailsToggle"), Content = "Details", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
        details.Visibility = Visibility.Collapsed;
        more.Click += (_, _) => details.Visibility = more.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        panel.Children.Add(more);
        panel.Children.Add(details);
        _content.Children.Add(Layout.Panel(panel));

        _content.Children.Add(Layout.Section("Preview"));
        var range = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        void Field(string label, double value, Action<double> set)
        {
            var box = new TextBox { Width = 72, Text = value.ToString("0.##", CultureInfo.CurrentCulture), Margin = new Thickness(8, 0, 6, 0) };
            AutomationProperties.SetName(box, label + ", in Hz");
            box.TextChanged += (_, _) =>
            {
                if (!double.TryParse(box.Text, NumberStyles.AllowDecimalPoint, CultureInfo.CurrentCulture, out var v)) return;
                set(v);
                Refresh();
            };
            range.Children.Add(Text(label, "Text.Soft", 12.5));
            range.Children.Add(box);
            var hz = Text("Hz", "Text.Muted", 12.5);
            hz.Margin = new Thickness(0, 0, 22, 0);
            range.Children.Add(hz);
        }
        Field("VRR minimum", _min, v => _min = v);
        Field("Maximum refresh rate", _max, v => _max = v);
        _content.Children.Add(range);
        _content.Children.Add(Layout.Muted(_rangeSource + " Changing these numbers only changes the preview.", 12));
        _content.Children.Add(preview);
        RenderSettings(gpu, VrrSection.Lfc, null);
        Refresh();
    }

    private void RenderPreview(StackPanel into, FrameSplit now, FrameSplit next)
    {
        into.Children.Clear();
        var range = new VrrRange(_min, _max);
        if (!range.IsValid) { into.Children.Add(Spaced(Layout.Notice("Enter a minimum of at least 1 Hz and a maximum above it.", Tone.Warn))); return; }
        static UIElement Spaced(FrameworkElement e) { e.Margin = new Thickness(0, 12, 0, 0); return e; }
        static string Span(LfcThresholds? t) => t == null ? "Never: the range is too narrow" : t.SinglePoint ? $"Below {t.StartsBelow:0.0} fps" : $"Below {t.StartsBelow:0.0} fps, until above {t.EndsAbove:0.0}";

        var changed = now != next;
        var steady = new Table([1, 1.4, 1.4, 1.4], "Frame rate", "NVIDIA default", "Now", changed ? "Your choice" : "Your choice (no change)");
        string Shows(double fps, FrameSplit f) { var n = LfcModel.Multiplier(fps, 1, range, f); return $"{n}× at {fps * n:0} Hz"; }
        foreach (var fps in new double[] { 24, 30, 40, 48, 55, 60, 72, 90, 120 }.Where(f => f <= _max))
            steady.Add(Shows(fps, now) != Shows(fps, next), $"{fps:0} fps", Shows(fps, FrameSplit.DriverDefault), Shows(fps, now), Shows(fps, next));
        steady.Add(changed, "Doubling", Span(LfcModel.Doubling(range, FrameSplit.DriverDefault)), Span(LfcModel.Doubling(range, now)), Span(LfcModel.Doubling(range, next)));
        into.Children.Add(Spaced(steady.Panel()));
        into.Children.Add(Note("For a steady frame rate that came down from a higher one. Calculated from how the driver is understood to choose, not measured."));

        var others = new Table([1, 1.8, 1.8], "Display maximum", "NVIDIA default", "Your choice");
        foreach (var hz in new[] { 120, 144, 165, 180, 240, 360, 480, _max }.Distinct().Order().Where(h => h > _min))
        {
            var r = new VrrRange(_min, hz);
            others.Add(hz == _max, $"{hz:0.##} Hz" + (hz == _max ? " (yours)" : ""), Span(LfcModel.Doubling(r, FrameSplit.DriverDefault)), Span(LfcModel.Doubling(r, next)));
        }
        into.Children.Add(Layout.Section($"Where doubling starts at other refresh rates, with a {_min:0.##} Hz minimum", 18));
        into.Children.Add(others.Panel());
    }

    // ---------- Review and apply ----------

    private void RenderReview(VrrGpuState gpu)
    {
        var rows = _plan.Preview(gpu.Compatibility);
        if (rows.Count == 0) { _reviewing = false; Render(); return; }
        _content.Children.Add(Layout.Section($"Review {rows.Count} change{(rows.Count == 1 ? "" : "s")} for {gpu.Gpu.Name}", 8));
        var list = new StackPanel();
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            var box = new StackPanel { Margin = new Thickness(16, 12, 16, 12) };
            var title = new WrapPanel();
            var name = Text(r.Setting.Title, "Text.Strong", strong: true);
            name.Margin = new Thickness(0, 0, 10, 0);
            title.Children.Add(name);
            var (risk, tone) = RiskLabel(r.Setting.Risk);
            title.Children.Add(Layout.Pill(risk, tone));
            var support = Layout.Pill(VrrCompatibility.Label(r.Support), r.Support == VrrSupport.Confirmed ? Tone.Ok : Tone.Warn);
            support.Margin = new Thickness(8, 0, 0, 0);
            title.Children.Add(support);
            box.Children.Add(title);
            var values = Layout.Detail([("Now", r.Current), ("New", r.Proposed), ("Driver default", r.Default), ("What it does", r.Setting.Effect), ("Side effects", r.Setting.SideEffect), ("Registry", r.Registry)]);
            values.Margin = new Thickness(0, 6, 0, 0);
            box.Children.Add(values);
            list.Children.Add(Layout.Line(box, i == rows.Count - 1));
        }
        _content.Children.Add(Layout.Panel(list));
        _content.Children.Add(Note($"Written to {gpu.Gpu.KeyPath}. The current values of all {VrrCatalog.ValueNames.Count} settings are saved first. They apply to every display on this card, and the driver reads them only when it starts."));
        var buttons = new WrapPanel { Margin = new Thickness(-8, 16, 0, 0) };
        buttons.Children.Add(Layout.Button("Apply and restart driver…", "Primary", async (_, _) => await ApplyAsync(gpu, rows, true), "Takes effect right away. Screens go black for a moment."));
        buttons.Children.Add(Layout.Button("Apply, restart later…", "Secondary", async (_, _) => await ApplyAsync(gpu, rows, false), "Saves the values. They take effect after you restart the PC or the driver."));
        buttons.Children.Add(Layout.Button("Back", "Ghost", (_, _) => { _reviewing = false; Render(); }));
        _content.Children.Add(buttons);
    }

    private static List<string> RestartWarnings()
    {
        var list = new List<string>();
        if (QuietMode.FullScreenAppActive) list.Add("A full-screen program is running right now. Close it first.");
        list.Add("All screens on this card go black for a few seconds, and windows may move.");
        list.Add("Running games, video, recordings and programs that use the graphics card can crash. Save your work and close them yourself; Amethyst closes nothing.");
        list.Add("If the picture doesn't come back, press Win+Ctrl+Shift+B, or restart the PC. If the card itself doesn't start again, Amethyst puts the previous values back.");
        return list;
    }

    private async Task ApplyAsync(VrrGpuState gpu, List<VrrPreviewRow> rows, bool restart)
    {
        var untested = rows.Any(r => r.Support == VrrSupport.Untested);
        var notes = rows.Select(r => $"{r.Setting.Title}: {r.Current} → {r.Proposed}").ToList();
        if (rows.Any(r => r.Setting.Risk == VrrRisk.Experimental)) notes.Add("Experimental settings are included. Their effect is only partly understood.");
        if (untested) notes.Add($"These settings were analysed on driver {VrrCatalog.AnalysedDriver}, not on your {gpu.Gpu.DriverVersion}.");
        if (restart) notes.AddRange(RestartWarnings());
        var accept = (untested, restart) switch
        {
            (true, true) => "I accept untested settings, and that the driver restart can crash running games and programs",
            (true, false) => "I accept that these settings are untested on my driver",
            (false, true) => "My work is saved, and the driver may restart now",
            _ => null,
        };
        if (!Dialog.Confirm(_main, restart ? "Apply and restart the display driver?" : "Apply these driver settings?",
                "These are undocumented NVIDIA settings. The current values are backed up first. Windows will ask for administrator permission.",
                restart ? "Apply and restart" : "Apply", DialogKind.Warning, notes, acknowledge: accept)) return;
        await RunAsync(new VrrApplyJob
        {
            Title = rows.Count == 1 ? rows[0].Setting.Title : $"{rows.Count} driver settings", GpuInstanceId = gpu.Gpu.InstanceId, DriverVersion = gpu.Gpu.DriverVersion ?? "",
            Changes = _plan.Changes(), AcceptUntested = untested, RestartDriver = restart,
        }, restart);
    }

    private async Task RestartAsync(VrrGpuState gpu)
    {
        if (!Dialog.Confirm(_main, "Restart the display driver?", "The driver then reads the saved settings. Windows will ask for administrator permission.", "Restart driver", DialogKind.Warning,
                RestartWarnings(), acknowledge: "My work is saved, and the driver may restart now")) return;
        await RunAsync(new VrrApplyJob { Title = "Display driver restart", GpuInstanceId = gpu.Gpu.InstanceId, DriverVersion = gpu.Gpu.DriverVersion ?? "", RestartDriver = true }, true);
    }

    private async Task RunAsync(OperationJob job, bool restart)
    {
        if (_busy) return;
        _busy = true;
        IsEnabled = false;
        try
        {
            var result = await Jobs.RunAsync(_main, job, needsAdmin: true, wantsRestorePoint: false);
            if (result == null) return; // cancelled, or already reported
            if (restart) WindowsVrrSystem.ForgetDriver();
            OperationHistory.Add("G-SYNC & VRR", job.Title, result.AllSucceeded ? OperationOutcome.Success : result.Results.Any(r => r.Success) ? OperationOutcome.Partial : OperationOutcome.Failed,
                result.Error ?? result.Results.FirstOrDefault(r => !r.Success)?.Message);
            Jobs.ShowResults(_main, PageTitle, result, result.AllSucceeded && !restart ? "The driver uses the new values after you restart the PC or the driver." : null);
        }
        finally { IsEnabled = true; _busy = false; }
        await LoadAsync();
    }

    // ---------- Backups ----------

    private void RenderBackups(VrrGpuState gpu)
    {
        var runs = _state!.Runs.Where(r => r.Kind != VrrRunKind.Restart && r.GpuInstanceId.Equals(gpu.Gpu.InstanceId, StringComparison.OrdinalIgnoreCase)).ToList();
        _content.Children.Add(Layout.Muted("Before each change Amethyst saves every setting on this page as it is, including which ones aren't set at all. Restoring puts all of them back to that moment, and is itself backed up first."));
        if (runs.Count == 0) { _content.Children.Add(new Border { Margin = new Thickness(0, 14, 0, 0), Child = Layout.Empty("No backups for this card yet. The first is saved when you apply a change.", "\uE81C") }); }
        else
        {
            var original = runs[^1];
            _content.Children.Add(Layout.Section("Backups", Layout.Button("Undo everything…", "Secondary", async (_, _) => await RestoreAsync(gpu, original, []), "Back to how it was before Amethyst's first change on this card"), 14));
            var list = new StackPanel();
            for (var i = 0; i < runs.Count; i++) list.Children.Add(BackupRow(gpu, runs[i], i == runs.Count - 1));
            _content.Children.Add(Layout.Panel(list));
        }
        var folder = new Button { Content = "Open the backup folder", Style = (Style)FindResource("Link"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 14, 0, 0) };
        folder.Click += (_, _) => Native.OpenFolder(VrrStore.Folder);
        _content.Children.Add(folder);
    }

    private Border BackupRow(VrrGpuState gpu, VrrRun run, bool last)
    {
        var summary = new StackPanel();
        summary.Children.Add(Text($"Before: {run.Title}", "Text.Strong"));
        var state = run.Finished == null ? "Interrupted; the values from before it are here" : run.Entries.All(e => e.Status == VrrEntryStatus.Applied) ? $"{run.Applied} changed" : $"{run.Applied} of {run.Entries.Count} changed";
        summary.Children.Add(Text($"{run.Started:g}  ·  {(run.Kind == VrrRunKind.Restore ? "restore" : "change")}  ·  {state}  ·  driver {run.DriverVersion}", "Text.Muted", 12.5));
        var restore = Layout.Button("Restore…", "Secondary", async (_, _) => await RestoreAsync(gpu, run, []), "Put every setting back as it was before this change");
        return Layout.Expandable(summary, restore, () =>
        {
            var sp = new StackPanel();
            sp.Children.Add(Layout.Detail(run.Entries.Select(e => (VrrCatalog.TitleOf(e.Name), $"{VrrCatalog.Describe(e.Name, e.From)} → {VrrCatalog.Describe(e.Name, e.To)}" + (e.Status == VrrEntryStatus.Applied ? "" : $"  ({e.Message ?? e.Status.ToString()})")))
                .Append(("Driver restart", run.RestartMessage ?? "")).Append(("Saved by", $"Amethyst {run.AppVersion}")).Append(("Adapter key", run.KeyPath)), 220));
            if (run.Entries.Count > 1)
            {
                var w = new WrapPanel { Margin = new Thickness(-8, 10, 0, 0) };
                foreach (var e in run.Entries) w.Children.Add(Layout.Button($"Restore only {VrrCatalog.TitleOf(e.Name)}…", "Ghost", async (_, _) => await RestoreAsync(gpu, run, [e.Name])));
                sp.Children.Add(w);
            }
            return sp;
        }, run.Title, last);
    }

    private async Task RestoreAsync(VrrGpuState gpu, VrrRun run, List<string> names)
    {
        var changes = run.Before.Where(b => VrrCatalog.IsManaged(b.Name) && (names.Count == 0 || names.Contains(b.Name, StringComparer.OrdinalIgnoreCase)))
            .Select(b => (b.Name, Now: gpu.Values.GetValueOrDefault(b.Name)?.Value, Then: VrrStored.From(b).Value)).Where(c => c.Now != c.Then)
            .Select(c => $"{VrrCatalog.TitleOf(c.Name)}: {VrrCatalog.Describe(c.Name, c.Now)} → {(c.Then == null ? VrrCatalog.Describe(c.Name, null) + " (not set)" : VrrCatalog.Describe(c.Name, c.Then))}").ToList();
        if (changes.Count == 0) { Dialog.Show(_main, "Nothing to restore", "Everything is already as this backup has it."); return; }
        if (run.DriverVersion != gpu.Gpu.DriverVersion) changes.Add($"This backup was made with driver {run.DriverVersion}. Driver {gpu.Gpu.DriverVersion} may treat these values differently.");
        changes.Add("If you restart the driver now:");
        changes.AddRange(RestartWarnings());
        var restart = Dialog.Ask(_main, "Restore these values?", $"From before \"{run.Title}\", {run.Started:g}. The current values are backed up first. Windows will ask for administrator permission.",
            "Restore and restart driver", "Restore, restart later", DialogKind.Warning, changes);
        if (restart == null) return;
        await RunAsync(new VrrRestoreJob { Title = $"Restore from before {run.Title}", GpuInstanceId = gpu.Gpu.InstanceId, BackupId = run.Id, Names = names, RestartDriver = restart.Value }, restart.Value);
    }

    /// <summary>A plain table: one line of captions, then rows. Highlighted rows use the accent colour in their last cell.</summary>
    private sealed class Table
    {
        private readonly Grid _grid = new() { Margin = new Thickness(16, 8, 16, 8) };

        public Table(double[] widths, params string[] captions)
        {
            foreach (var w in widths) _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
            Line(captions, _ => "Text.Muted");
        }

        public void Add(params string[] cells) => Add(false, cells);
        public void Add(bool highlight, params string[] cells) => Line(cells, i => i == 0 ? "Text.Strong" : highlight && i == cells.Length - 1 ? "Accent.Text" : "Text");

        private void Line(string[] cells, Func<int, string> brush)
        {
            var row = _grid.RowDefinitions.Count;
            _grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var i = 0; i < cells.Length; i++)
            {
                var t = Text(cells[i], brush(i), 12.5);
                t.Margin = new Thickness(0, 4, 12, 4);
                Grid.SetRow(t, row);
                Grid.SetColumn(t, i);
                _grid.Children.Add(t);
            }
        }

        public Border Panel() => Layout.Panel(_grid);
    }
}
