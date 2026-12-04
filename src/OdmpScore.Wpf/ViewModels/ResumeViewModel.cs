using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OdmpScore.Core.Domain;
using OdmpScore.Storage;
using OdmpScore.Wpf.Resources;

namespace OdmpScore.Wpf.ViewModels;

/// <summary>How the question about a match found at start was answered.</summary>
public enum ResumeChoice
{
    None,
    Resumed,
    Discarded,
}

/// <summary>
/// The question at start after a crash or a closed program: a running match was found, go on with it or
/// throw it away. Discarding sends <c>match.deleted</c> if anything of the match has been sent, so the receiver does not keep a match
/// nobody finished. A file that cannot be read is set aside and reported, and the program starts without a match.
/// </summary>
public sealed class ResumeViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly RestoredMatch? _found;
    private ResumeChoice _choice;

    public ResumeViewModel(AppServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;

        var load = services.Sessions.Load(services.Clock);
        switch (load.Status)
        {
            case StoreStatus.Ok:
                _found = load.Match;
                Summary = Describe(_found!.Session.Snapshot);
                break;
            case StoreStatus.Missing:
                break;
            case StoreStatus.Corrupt:
                Problem = Strings.Format("Resume.Corrupt", load.Detail ?? string.Empty);
                break;
            default:
                Problem = Strings.Get("Resume.Newer");
                break;
        }

        ResumeCommand = new RelayCommand(() => Resume(), () => HasSession && _choice == ResumeChoice.None);
        DiscardCommand = new RelayCommand(() => Discard(), () => HasSession && _choice == ResumeChoice.None);
    }

    /// <summary>Whether a match was found that can be continued.</summary>
    public bool HasSession => _found is not null;

    /// <summary>The match in a line: the players, the leg, the standing and when it began.</summary>
    public string Summary { get; } = string.Empty;

    /// <summary>Why a session file could not be used (damaged, or from a newer version); empty if there is none or it is fine.</summary>
    public string Problem { get; } = string.Empty;

    public ResumeChoice Choice
    {
        get => _choice;
        private set => SetProperty(ref _choice, value);
    }

    /// <summary>The match that was taken up again, after <see cref="Resume"/>.</summary>
    public MatchViewModel? Match { get; private set; }

    /// <summary>Raised when the question is answered (the dialog closes).</summary>
    public event EventHandler? Answered;

    public IRelayCommand ResumeCommand { get; }

    public IRelayCommand DiscardCommand { get; }

    /// <summary>Goes on with the match: it is connected to the sending, the saving and the CSV again, with the revisions it had.</summary>
    public MatchViewModel? Resume()
    {
        if (_found is null || _choice != ResumeChoice.None)
        {
            return null;
        }

        Match = new MatchViewModel(_services, _found.Session, _found.Metadata);
        Choice = ResumeChoice.Resumed;
        Finish();
        return Match;
    }

    /// <summary>Throws the match away: a deletion goes out if anything was sent, the session file goes.</summary>
    public bool Discard()
    {
        if (_found is null || _choice != ResumeChoice.None)
        {
            return false;
        }

        _services.DiscardMatch(_found.Session.Snapshot.MatchId, deleteSessionFile: true);
        Choice = ResumeChoice.Discarded;
        Finish();
        return true;
    }

    private void Finish()
    {
        ResumeCommand.NotifyCanExecuteChanged();
        DiscardCommand.NotifyCanExecuteChanged();
        Answered?.Invoke(this, EventArgs.Empty);
    }

    private static string Describe(MatchSnapshot snapshot)
    {
        var names = string.Join(" – ", snapshot.Sides.Select(s => s.Name));
        var legs = string.Join(":", snapshot.Result.Legs.Select(l => l.ToString(CultureInfo.CurrentCulture)));
        var leg = snapshot.Legs.Count > 0 ? snapshot.Legs[^1].Number : 0;
        var since = snapshot.PlayedAt.ToString("dd.MM. HH:mm", CultureInfo.CurrentCulture);
        return snapshot.Phase switch
        {
            MatchPhase.Setup => Strings.Format("Resume.SummarySetup", names, since),
            MatchPhase.Finished => Strings.Format("Resume.SummaryFinished", names, legs, since),
            _ => Strings.Format("Resume.Summary", names, leg, legs, since),
        };
    }
}
