using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OdmpScore.Core;
using OdmpScore.Core.Csv;
using OdmpScore.Core.Domain;
using OdmpScore.Core.Input;
using OdmpScore.Odmp;
using OdmpScore.Storage;
using OdmpScore.Sync;
using OdmpScore.Wpf.Resources;

namespace OdmpScore.Wpf.ViewModels;

/// <summary>The kinds of questions the match asks the operator.</summary>
public enum DecisionKind
{
    Starter,
    Throwers,
    CheckoutDarts,
    RoundLimitWinner,
    EndMatch,
    AbortComputer,
    LegShot,
}

/// <summary>One answer of a decision; <see cref="Number"/> is the key (1, 2, 3, …) that chooses it.</summary>
public sealed record DecisionOption(int Number, string Label, bool IsEnabled);

/// <summary>A question with its answers: who throws first, how many darts the finish took, who won a leg at the round limit, how the match ended.</summary>
public sealed record Decision(DecisionKind Kind, string Title, IReadOnlyList<DecisionOption> Options);

/// <summary>A button of the choice of the starter.</summary>
public sealed record StarterChoice(int Side, string Name);
