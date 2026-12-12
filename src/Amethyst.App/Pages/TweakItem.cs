using System.Windows.Media;
using Amethyst.Core.Tweaks;

namespace Amethyst.App.Pages;

/// <summary>A row on a tweak page: the definition, its detected state, and what the user wants.</summary>
public sealed class TweakItem : Observable
{
    public Tweak Tweak { get; }
    private TweakState _state = TweakState.NotApplied;
    private bool _desired;
    private bool _expanded;
    private bool _highlighted;

    public TweakItem(Tweak tweak) => Tweak = tweak;

    public string Name => Tweak.Name;
    public string Description => Tweak.Description;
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
    public Brush RiskBrush => Tweak.Risk switch { Risk.Safe => Brushes2.Muted, Risk.Moderate => Brushes2.Warn, _ => Brushes2.Bad };
    public bool NeedsAdmin => Tweak.RequiresAdmin;
    public string CategoryId => Tweak.Category?.Id ?? "";
    public string CategoryTitle => Tweak.Category?.Title ?? "";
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

    /// <summary>Set when search opens this tweak, to mark the row.</summary>
    public bool Highlighted { get => _highlighted; set => Set(ref _highlighted, value); }

    public string ChangesText => string.Join("\n", Tweak.Registry.Select(r => r.ToString())
        .Concat(Tweak.Services.Select(s => $"Service {s.Name}: startup {s.Startup} (Windows default: {s.Default})"))
        .Concat(Tweak.Steps.Select(s => s.Describe() + (s.Admin ? "  [admin]" : ""))));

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
        true => "Recommended: apply",
        false => "Recommended: leave off unless you need it",
        _ => "Personal preference",
    };

    public TweakState State
    {
        get => _state;
        set
        {
            _state = value;
            _desired = IsApplied;
            Raise(); Raise(nameof(Desired)); Raise(nameof(IsPending)); Raise(nameof(StatusText)); Raise(nameof(StatusBrush)); Raise(nameof(CanToggle)); Raise(nameof(CompatibilityText));
        }
    }

    public bool Desired
    {
        get => _desired;
        set
        {
            // A retired tweak can be switched off (undone) but never on.
            if (IsRetired && value && !IsApplied) { Raise(); return; }
            if (Set(ref _desired, value)) { Raise(nameof(IsPending)); Raise(nameof(StatusText)); Raise(nameof(StatusBrush)); PendingChanged?.Invoke(); }
        }
    }

    public bool Expanded { get => _expanded; set => Set(ref _expanded, value); }

    public bool CanToggle => IsToggle && _state.Status is not (TweakStatus.Unavailable or TweakStatus.Error) && (!IsRetired || (IsApplied && HasBackup));

    /// <summary>Applied. For a retired tweak, partly applied counts too, so its switch is on and can be turned off to undo it.</summary>
    public bool IsApplied => _state.Status == TweakStatus.Applied || (IsRetired && _state.Status == TweakStatus.Partial);

    /// <summary>Pending when the switch differs from reality. Partial counts as "not applied" for the switch.</summary>
    public bool IsPending => IsToggle && CanToggle && _desired != IsApplied;

    public string StatusText => IsPending
        ? (_desired ? "Will apply" : "Will undo")
        : IsRetired && IsApplied ? "Removed from Amethyst: undo recommended"
        : _state.Status switch
        {
            TweakStatus.Applied => "Applied",
            TweakStatus.Partial => "Needs attention: partly applied",
            TweakStatus.Unavailable => "Unsupported",
            TweakStatus.Error => "Unknown: couldn't read",
            _ => IsAction ? "" : "Not applied",
        };

    public Brush StatusBrush => IsPending ? Brushes2.Accent : IsRetired && IsApplied ? Brushes2.Warn : _state.Status switch
    {
        TweakStatus.Applied => Brushes2.Ok,
        TweakStatus.Partial => Brushes2.Warn,
        TweakStatus.Error => Brushes2.Bad,
        _ => Brushes2.Muted,
    };

    public event Action? PendingChanged;
}
