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

    public TweakItem(Tweak tweak) => Tweak = tweak;

    public string Name => Tweak.Name;
    public string Description => Tweak.Description;
    public string Impact => Tweak.Impact;
    public bool IsAction => Tweak.Kind == TweakKind.Action;
    public bool IsToggle => !IsAction;
    public bool IsRecommended => Tweak.Recommended == true;
    public string RiskText => Tweak.Risk.ToString().ToUpperInvariant();
    public Brush RiskBrush => Tweak.Risk switch { Risk.Safe => Brushes2.Muted, Risk.Moderate => Brushes2.Warn, _ => Brushes2.Bad };
    public bool NeedsAdmin => Tweak.RequiresAdmin;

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

    public string RecommendationText => Tweak.Recommended switch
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
            _desired = value.Status == TweakStatus.Applied;
            Raise(); Raise(nameof(Desired)); Raise(nameof(IsPending)); Raise(nameof(StatusText)); Raise(nameof(StatusBrush)); Raise(nameof(CanToggle));
        }
    }

    public bool Desired
    {
        get => _desired;
        set { if (Set(ref _desired, value)) { Raise(nameof(IsPending)); Raise(nameof(StatusText)); Raise(nameof(StatusBrush)); PendingChanged?.Invoke(); } }
    }

    public bool Expanded { get => _expanded; set => Set(ref _expanded, value); }

    public bool CanToggle => IsToggle && _state.Status is not (TweakStatus.Unavailable or TweakStatus.Error);

    public bool IsApplied => _state.Status == TweakStatus.Applied;

    /// <summary>Pending when the switch differs from reality. Partial counts as "not applied" for the switch.</summary>
    public bool IsPending => IsToggle && CanToggle && _desired != IsApplied;

    public string StatusText => IsPending
        ? (_desired ? "Will apply" : "Will undo")
        : _state.Status switch
        {
            TweakStatus.Applied => "Applied",
            TweakStatus.Partial => "Partly applied",
            TweakStatus.Unavailable => _state.Reason ?? "Unavailable",
            TweakStatus.Error => "Could not read",
            _ => IsAction ? "" : "Not applied",
        };

    public Brush StatusBrush => IsPending ? Brushes2.Accent : _state.Status switch
    {
        TweakStatus.Applied => Brushes2.Ok,
        TweakStatus.Partial => Brushes2.Warn,
        TweakStatus.Error => Brushes2.Bad,
        _ => Brushes2.Muted,
    };

    public event Action? PendingChanged;
}
