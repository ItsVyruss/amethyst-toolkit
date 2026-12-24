using System.Windows.Media;
using Amethyst.Core.Library;
using Amethyst.Core.Tweaks;

namespace Amethyst.App.Pages;

/// <summary>A row in a tweak list: a tweak or a tool, with what the user has marked about it.</summary>
public abstract class LibraryItem(LibraryEntry entry) : Observable
{
    private bool _highlighted, _showPlace, _favorite = UserLibrary.Current.IsFavorite(entry.Id);

    public LibraryEntry Entry { get; } = entry;
    public string Name => Entry.Name;
    public string Description => Entry.Description;
    public string PlaceText => Entry.Breadcrumb;
    public string TagsText => string.Join("  ·  ", Entry.Tags);
    public virtual EntryState Known => new(TweakState.NotApplied, false, null, false);

    /// <summary>Where it lives, under the name. Only in lists that aren't grouped by category.</summary>
    public bool ShowPlace { get => _showPlace; set => Set(ref _showPlace, value); }

    /// <summary>Set when search opens this item, to mark the row.</summary>
    public bool Highlighted { get => _highlighted; set => Set(ref _highlighted, value); }

    public bool Favorite
    {
        get => _favorite;
        set
        {
            if (!Set(ref _favorite, value)) return;
            Raise(nameof(StarGlyph)); Raise(nameof(StarTip));
            UserLibrary.Current.SetFavorite(Entry.Id, value);
        }
    }

    /// <summary>Reads the star again after it was changed elsewhere, without saving it back.</summary>
    public void SyncFavorite()
    {
        if (Set(ref _favorite, UserLibrary.Current.IsFavorite(Entry.Id), nameof(Favorite))) { Raise(nameof(StarGlyph)); Raise(nameof(StarTip)); }
    }

    public string StarGlyph => _favorite ? "\uE735" : "\uE734";
    public string StarTip => _favorite ? "Remove from favorites" : "Add to favorites";
}

/// <summary>A subcategory heading between rows.</summary>
public sealed record GroupRow(string Title, int Count);

/// <summary>A page or Windows tool that is opened, not switched.</summary>
public sealed class ToolItem(LibraryEntry entry) : LibraryItem(entry)
{
    public Tool Tool => Entry.Tool!;
    public bool Available { get; } = HardwareFacts.Has(entry.Requires);
    public string KindText => Available ? Tool.KindLabel : $"Needs {HardwareFacts.Describe(Entry.Requires!)}";
    public string OpenTip => Tool.Kind switch
    {
        ToolKind.Page => $"Open {Name} in Amethyst", ToolKind.WindowsSettings => "Opens Windows Settings. Changes you make there are Windows' own, so Amethyst doesn't back them up.",
        _ => "Opens a program that comes with Windows. Changes you make there aren't backed up by Amethyst.",
    };
}

/// <summary>A tweak: the definition, its detected state, and what the user wants.</summary>
public sealed class TweakItem : LibraryItem
{
    public Tweak Tweak { get; }
    private TweakState _state = TweakState.NotApplied;
    private bool _desired;
    private bool _expanded;
    private bool _technical;

    public TweakItem(LibraryEntry entry) : base(entry) => Tweak = entry.Tweak!;

    public override EntryState Known => new(_state, HasBackup, Changed, Updated);
    /// <summary>When Amethyst first changed it, from its backup.</summary>
    public DateTime? Changed { get; set; }
    /// <summary>Applied by an older Amethyst whose definition set other values.</summary>
    public bool Updated { get; set; }
    public string Impact => Tweak.Impact;
    public bool IsAction => Tweak.Kind == TweakKind.Action;
    public bool IsToggle => !IsAction;
    public bool IsRecommended => !IsRetired && Tweak.Recommended == true;
    /// <summary>Removed from Amethyst: shown only while still applied on this PC, and can only be undone.</summary>
    public bool IsRetired => Tweak.Retired;

    /// <summary>
    /// The Toolkit holds a backup for this tweak, so it applied it itself. A retired tweak is only offered for undo
    /// then: the same value set by a playbook (.apbx) is the playbook's to manage, not the Toolkit's.
    /// </summary>
    public bool HasBackup { get; set; }

    /// <summary>A retired tweak this PC still has from the Toolkit: listed so it can be undone.</summary>
    public bool ShowRetired => IsRetired && IsApplied && HasBackup;
    public string RiskText => Tweak.Risk.ToString().ToUpperInvariant();
    public string RiskLabel => Tweak.Risk == Risk.Advanced ? "High risk" : "Moderate risk";
    public bool ShowRisk => Tweak.Risk != Risk.Safe;
    public string ImpactText => string.IsNullOrWhiteSpace(Tweak.Impact) ? "None noted." : Tweak.Impact;

    public string RiskExplanation => Tweak.Risk switch
    {
        Risk.Safe when !IsToggle => "Low.",
        Risk.Moderate when !IsToggle => "Moderate. Read the trade-off first.",
        Risk.Safe => "Low. Changes a preference and reverts cleanly from its backup.",
        Risk.Moderate => "Moderate. Turns off something some people rely on; read the trade-off first. Reverts cleanly from its backup.",
        _ => "Advanced. Can break a feature or depend on your hardware. Apply only if you know you need it; a restore point is offered first.",
    };
    public Brush RiskBrush => Tweak.Risk switch { Risk.Safe => Brushes2.Muted, Risk.Moderate => Brushes2.Warn, _ => Brushes2.Bad };
    public bool NeedsAdmin => Tweak.RequiresAdmin;
    public bool RequiresRestart => Tweak.Restart != RestartRequirement.None;

    /// <summary>Windows versions it applies to, and whether it needs administrator rights.</summary>
    public string CompatibilityText
    {
        get
        {
            var builds = (Tweak.MinBuild, Tweak.MaxBuild) switch
            {
                (> 0, > 0) => $"Windows builds {Tweak.MinBuild} to {Tweak.MaxBuild}",
                (> 0, _) => $"Windows build {Tweak.MinBuild} and later" + (Tweak.MinBuild >= 22000 ? " (Windows 11)" : ""),
                (_, > 0) => $"Windows builds up to {Tweak.MaxBuild}",
                _ => "Windows 10 and 11",
            };
            var supported = _state.Status == TweakStatus.Unavailable ? $"  ·  Not available here: {_state.Reason}" : "";
            return builds + (NeedsAdmin ? "  ·  needs administrator rights" : "  ·  no administrator rights needed") + supported;
        }
    }

    public string AlsoText => string.Join("\n", Entry.Also.Select(a => Taxonomy.Breadcrumb(a)));
    public string FiledUnder => PlaceText + (Entry.Also.Count > 0 ? "\nAlso listed under " + string.Join(", ", Entry.Also.Select(a => Taxonomy.Breadcrumb(a))) : "");

    /// <summary>What it is now and what Amethyst suggests, side by side.</summary>
    public string StateText => IsAction ? "" : (_state.Status switch
    {
        TweakStatus.Applied => "On", TweakStatus.Partial => "Partly on", TweakStatus.Unavailable => "Not available on this PC", TweakStatus.Error => "Couldn't be read", _ => "Off",
    }) + (Changed is { } c && HasBackup ? $", changed by Amethyst on {c:g}" : IsApplied ? ", not set by Amethyst" : "")
       + (Updated ? ". A newer version of this tweak sets different values: apply it again to update it." : "");

    /// <summary>Registry paths, evidence and sources, for those who want them.</summary>
    public bool ShowTechnical { get => _technical; set { if (Set(ref _technical, value)) { Raise(nameof(TechnicalChevron)); Raise(nameof(ValuesText)); Raise(nameof(HasValues)); } } }
    public string TechnicalChevron => _technical ? "\uE70D" : "\uE76C";

    public string ChangesText => string.Join("\n", Tweak.Registry.Select(r => r.ToString())
        .Concat(Tweak.Services.Select(s => $"Service {s.Name}: startup {s.Startup} (Windows default: {s.Default})"))
        .Concat(Tweak.Steps.Select(s => s.Describe() + (s.Admin ? "  [admin]" : ""))));

    /// <summary>Now, what the tweak sets and the saved original. Read only while Technical details is open.</summary>
    public string ValuesText => _technical && IsToggle ? TweakValues.Describe(TweakValues.Read(Tweak)) : "";
    public bool HasValues => _technical && IsToggle;
    public bool ShowSteps => !IsToggle;

    public string RestartText => Tweak.Restart switch
    {
        RestartRequirement.Explorer => "Takes effect after restarting Explorer.",
        RestartRequirement.SignOut => "Takes effect after signing out.",
        RestartRequirement.Reboot => "Takes effect after restarting the PC.",
        RestartRequirement.App => "Takes effect after restarting the app.",
        _ => "Takes effect immediately.",
    };

    public string RecommendationText => IsRetired ? "Removed from Amethyst, undo it: " + Tweak.RetiredReason : Tweak.Recommended switch
    {
        true => "On",
        false => "Off, unless you need what it does",
        _ => "Up to you: it is a preference",
    };

    public TweakState State
    {
        get => _state;
        set
        {
            _state = value;
            _desired = IsApplied;
            Raise(); Raise(nameof(Desired)); Raise(nameof(IsPending)); Raise(nameof(StatusText)); Raise(nameof(StatusBrush)); Raise(nameof(CanToggle)); Raise(nameof(CompatibilityText));
            Raise(nameof(StatusBackground)); Raise(nameof(StatusTooltip)); Raise(nameof(HasStatus)); Raise(nameof(SwitchTooltip)); Raise(nameof(CanApplyNow)); Raise(nameof(CanRevertNow)); Raise(nameof(ShowRecommended)); Raise(nameof(UndoText)); Raise(nameof(StateText));
        }
    }

    public bool Desired
    {
        get => _desired;
        set
        {
            // A retired tweak can be switched off (undone) but never on.
            if (IsRetired && value && !IsApplied) { Raise(); return; }
            if (Set(ref _desired, value)) { Raise(nameof(IsPending)); Raise(nameof(StatusText)); Raise(nameof(StatusBrush)); Raise(nameof(StatusBackground)); Raise(nameof(StatusTooltip)); Raise(nameof(ShowRecommended)); PendingChanged?.Invoke(); }
        }
    }

    public bool Expanded { get => _expanded; set { if (Set(ref _expanded, value)) { Raise(nameof(Chevron)); if (value) Opened?.Invoke(); } } }

    public string Chevron => _expanded ? "\uE70D" : "\uE76C";

    /// <summary>"Recommended" next to the name, only while there is something to do about it.</summary>
    public bool ShowRecommended => TweakRunner.IsTodo(Tweak, _state) && !IsPending;

    // ---------- Audit ----------

    public string EvidenceText => Tweak.Audit switch
    {
        AuditClass.Verified => "Verified: Windows has this setting and it does what is described.",
        AuditClass.Situational => "Valid, but only useful on some PCs or for some people.",
        AuditClass.Unverified => "Unverified: no reliable source confirms the effect on current Windows, so it is never recommended.",
        AuditClass.Redundant => "Unnecessary: Windows already behaves this way.",
        AuditClass.Obsolete => "Obsolete: it belongs to something Windows no longer has.",
        AuditClass.Unsupported => "Unsupported: this Windows version ignores it.",
        AuditClass.Harmful => "Potentially harmful.",
        _ => "",
    };
    public string TechnicalText => Tweak.Technical ?? "";
    public bool HasTechnical => TechnicalText.Length > 0;
    public string EffectText => Tweak.Effect ?? "";
    public bool HasEffect => EffectText.Length > 0;
    public bool HasSource => !string.IsNullOrEmpty(Tweak.Source);
    public string UndoText => IsAction ? "This is a one-time action. It can't be undone."
        : HasBackup ? "The original values are saved, so it can be restored exactly."
        : IsApplied ? "Amethyst didn't apply this, so it has no original values. Reverting sets the Windows defaults instead."
        : "The original values are saved before anything is changed, so it can be restored exactly.";

    /// <summary>"Apply now" / "Revert now" in the details: act on this one tweak immediately.</summary>
    public bool CanApplyNow => IsToggle && CanToggle && !IsApplied;
    public bool CanRevertNow => IsToggle && CanToggle && IsApplied;

    public bool CanToggle => IsToggle && _state.Status is not (TweakStatus.Unavailable or TweakStatus.Error) && (!IsRetired || (IsApplied && HasBackup));

    /// <summary>Applied. For a retired tweak, partly applied counts too, so its switch is on and can be turned off to undo it.</summary>
    public bool IsApplied => _state.Status == TweakStatus.Applied || (IsRetired && _state.Status == TweakStatus.Partial);

    /// <summary>Pending when the switch differs from reality. Partial counts as "not applied" for the switch.</summary>
    public bool IsPending => IsToggle && CanToggle && _desired != IsApplied;

    public string StatusText => IsPending
        ? (_desired ? "Will apply" : "Will undo")
        : IsRetired && IsApplied ? "No longer offered"
        : _state.Status switch
        {
            TweakStatus.Applied => "Applied",
            TweakStatus.Partial => "Partly applied",
            TweakStatus.Unavailable => "Not available",
            TweakStatus.Error => "Couldn't read",
            _ => IsAction ? "" : "Not applied",
        };

    public Brush StatusBrush => IsPending ? Brushes2.Accent : IsRetired && IsApplied ? Brushes2.Warn : _state.Status switch
    {
        TweakStatus.Applied => Brushes2.Ok,
        TweakStatus.Partial => Brushes2.Warn,
        TweakStatus.Error => Brushes2.Bad,
        _ => Brushes2.Muted,
    };

    public Brush StatusBackground => IsPending ? Brushes2.Get("Accent.Bg") : _state.Status switch
    {
        TweakStatus.Applied => Brushes2.Get("Status.Ok.Bg"),
        TweakStatus.Partial => Brushes2.Get("Status.Warn.Bg"),
        TweakStatus.Error => Brushes2.Get("Status.Bad.Bg"),
        _ => Brushes2.Get("Neutral.Bg"),
    };

    public bool HasStatus => StatusText.Length > 0;

    public string StatusTooltip => IsPending
        ? (_desired ? "Staged: applies when you select Apply changes." : "Staged: reverts when you select Apply changes.")
        : _state.Status switch
        {
            TweakStatus.Applied => "In place on this PC, read from the registry.",
            TweakStatus.Partial => "Needs attention: only some of its values are in place. " + (_state.Reason ?? "Apply it again to finish it."),
            TweakStatus.Unavailable => "Not available on this PC. " + (_state.Reason ?? ""),
            TweakStatus.Error => "Couldn't read its current values. " + (_state.Reason ?? ""),
            _ => "Not in place on this PC.",
        };

    public string SwitchTooltip => !CanToggle
        ? "Can't be changed on this PC. See its status."
        : "On applies it, off reverts it. Changes are staged until you select Apply changes.";

    public event Action? PendingChanged;
    /// <summary>Its details were opened.</summary>
    public event Action? Opened;
}
