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
    public string RiskLabel => Tweak.Risk == Risk.Advanced ? "High risk" : "Moderate risk";
    public bool ShowRisk => Tweak.Risk != Risk.Safe;
    public string ImpactText => string.IsNullOrWhiteSpace(Tweak.Impact) ? "None noted." : Tweak.Impact;

    public string RiskExplanation => Tweak.Risk switch
    {
        Risk.Safe => "Low. Changes a preference and reverts cleanly from its backup.",
        Risk.Moderate => "Moderate. Turns off something some people rely on; read the trade-off first. Reverts cleanly from its backup.",
        _ => "Advanced. Can break a feature or depend on your hardware. Apply only if you know you need it; a restore point is offered first.",
    };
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
            Raise(nameof(StatusBackground)); Raise(nameof(StatusTooltip)); Raise(nameof(HasStatus)); Raise(nameof(SwitchTooltip)); Raise(nameof(CanApplyNow)); Raise(nameof(CanRevertNow)); Raise(nameof(ShowRecommended)); Raise(nameof(UndoText));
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

    public bool Expanded { get => _expanded; set { if (Set(ref _expanded, value)) Raise(nameof(Chevron)); } }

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
}
