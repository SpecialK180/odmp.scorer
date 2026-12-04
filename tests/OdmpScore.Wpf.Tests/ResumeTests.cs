using System.Net;
using System.Net.Http;
using System.Text;
using OdmpScore.Core.Domain;
using OdmpScore.Odmp;
using OdmpScore.Storage;
using OdmpScore.TestKit;
using OdmpScore.Wpf.ViewModels;

namespace OdmpScore.Wpf.Tests;

public sealed class ResumeTests : IDisposable
{
    private const string MatchIdText = "6f1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55";

    private static readonly string[] Scores = ["60", "45", "26", "30"];

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "odmpscore-tests-" + Guid.NewGuid().ToString("N"));
    private readonly ManualClock _clock = new();
    private readonly FakeReceiver _receiver;
    private readonly List<IDisposable> _disposables = [];

    public ResumeTests()
    {
        _receiver = new FakeReceiver(_clock);
        _receiver.AddToken("good-token", "acc");
    }

    public void Dispose()
    {
        foreach (var d in _disposables)
        {
            d.Dispose();
        }

        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    private sealed class ReceiverHandler(FakeReceiver receiver) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            var response = receiver.Handle(new ReceiverRequest(request.Method.Method, request.RequestUri!.PathAndQuery, request.Headers.Authorization?.ToString(), body));
            if (response.Lost)
            {
                throw new HttpRequestException("lost");
            }

            var message = new HttpResponseMessage((HttpStatusCode)response.Status);
            if (response.Body is not null)
            {
                message.Content = new StringContent(response.Body, Encoding.UTF8, "application/json");
            }

            return message;
        }
    }

    private sealed class FixedId(Guid id) : OdmpScore.Core.IIdGenerator
    {
        public Guid NewId() => id;
    }

    // One run of the program on the files in the directory.
    private AppServices Run(bool configured = true)
    {
        var services = AppComposition.Create(new StoragePaths(_dir), new ReceiverHandler(_receiver), "TESTPC");
        _disposables.Add(services);
        if (configured)
        {
            services.UpdateSettings(services.Settings with { BaseUrl = "https://scores.example/" });
            services.UpdateToken("good-token");
        }

        return services;
    }

    private MatchViewModel Play(AppServices services, int visits = 2, GameRules? rules = null)
    {
        var sides = new[] { Side.Human("Jane Doe").Value!, Side.Human("John Smith").Value! };
        var session = MatchSession.Create(rules ?? GameRules.FromBestOf(3, startScore: 101).Value!, sides, true, services.Clock, new FixedId(Guid.Parse(MatchIdText))).Value!;
        var vm = new MatchViewModel(services, session, new MatchMetadata(Event: "League"));
        _disposables.Add(vm);
        vm.Start(0);
        foreach (var score in Scores.Take(visits))
        {
            vm.InputText = score;
            Assert.True(vm.Submit());
        }

        return vm;
    }

    private static async Task Send(AppServices services)
    {
        for (var i = 0; i < 5 && services.Outbox.Items.Count > 0; i++)
        {
            await services.Sync.TickAsync();
        }
    }

    // --- Nothing to resume ---

    [Fact]
    public void Without_a_session_file_nothing_is_asked()
    {
        var resume = new ResumeViewModel(Run());

        Assert.False(resume.HasSession);
        Assert.Equal(string.Empty, resume.Summary);
        Assert.Equal(string.Empty, resume.Problem);
        Assert.False(resume.ResumeCommand.CanExecute(null));
        Assert.Null(resume.Resume());
        Assert.False(resume.Discard());
    }

    // --- Resuming ---

    [Fact]
    public void A_match_left_running_is_found_and_described_in_one_line()
    {
        Play(Run());

        var resume = new ResumeViewModel(Run());

        Assert.True(resume.HasSession);
        Assert.Contains("Jane Doe – John Smith", resume.Summary, StringComparison.Ordinal);
        Assert.Contains("leg 1", resume.Summary, StringComparison.Ordinal);
        Assert.Contains("score 0:0", resume.Summary, StringComparison.Ordinal);
        Assert.True(resume.ResumeCommand.CanExecute(null));
        Assert.True(resume.DiscardCommand.CanExecute(null));
    }

    [Fact]
    public void A_match_that_was_set_up_but_not_started_is_described_as_such()
    {
        var services = Run();
        var sides = new[] { Side.Human("Jane Doe").Value!, Side.Human("John Smith").Value! };
        var session = MatchSession.Create(GameRules.FromFirstTo(1).Value!, sides, true, services.Clock, services.Ids).Value!;
        _disposables.Add(new MatchViewModel(services, session));

        var resume = new ResumeViewModel(Run());

        Assert.Contains("not started yet", resume.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void Resuming_gives_the_same_match_connected_again_and_play_goes_on()
    {
        var first = Play(Run(), visits: 3);
        var journal = first.Session.Journal;
        var second = Run();

        var resume = new ResumeViewModel(second);
        var match = resume.Resume();

        Assert.NotNull(match);
        Assert.Same(match, resume.Match);
        Assert.Equal(ResumeChoice.Resumed, resume.Choice);
        Assert.Equal(journal, match.Session.Journal);
        Assert.Equal(MatchIdText, match.Session.Snapshot.MatchId.ToString("D"));
        Assert.Equal("League", match.Metadata.Event);
        Assert.Equal(first.Remaining, match.Remaining);
        Assert.Equal(first.Rows.Select(r => string.Join("|", r.Cells)), match.Rows.Select(r => string.Join("|", r.Cells)));
        Assert.Single(second.Outbox.Items, i => i.MatchId == MatchIdText);

        match.InputText = "20";
        Assert.True(match.Submit());
        Assert.Equal(journal.Count + 1, second.Sessions.Load(second.Clock).Match!.Session.Journal.Count);
    }

    [Fact]
    public async Task A_resumed_match_continues_with_the_revisions_it_had()
    {
        var first = Run();
        var match = Play(first);
        await Send(first);
        var before = _receiver.Find("acc", MatchIdText)!.Revision;
        match.Dispose();

        var second = Run();
        var resumed = new ResumeViewModel(second).Resume()!;
        resumed.InputText = "10";
        resumed.Submit();
        await Send(second);

        Assert.True(_receiver.Find("acc", MatchIdText)!.Revision > before);
        Assert.Equal<long>([.. _receiver.Applied.Select(a => a.Revision).Order()], [.. _receiver.Applied.Select(a => a.Revision)]);
    }

    [Fact]
    public void The_question_can_be_answered_only_once()
    {
        Play(Run());
        var resume = new ResumeViewModel(Run());
        var answered = 0;
        resume.Answered += (_, _) => answered++;

        Assert.NotNull(resume.Resume());

        Assert.Null(resume.Resume());
        Assert.False(resume.Discard());
        Assert.False(resume.ResumeCommand.CanExecute(null));
        Assert.Equal(1, answered);
    }

    // --- Discarding ---

    [Fact]
    public void Discarding_a_match_nothing_of_which_was_sent_leaves_no_trace()
    {
        var first = Run(configured: false);
        Play(first);

        var second = Run(configured: false);
        var resume = new ResumeViewModel(second);
        Assert.True(resume.Discard());

        Assert.Equal(ResumeChoice.Discarded, resume.Choice);
        Assert.False(File.Exists(second.Paths.Session));
        Assert.Empty(second.Outbox.Items);
        Assert.Empty(second.History.List());
        Assert.False(new ResumeViewModel(Run(configured: false)).HasSession);
    }

    [Fact]
    public async Task Discarding_a_match_that_was_sent_deletes_it_at_the_receiver()
    {
        var first = Run();
        var match = Play(first);
        await Send(first);
        Assert.False(_receiver.Find("acc", MatchIdText)!.Withdrawn);
        match.Dispose();

        var second = Run();
        var resume = new ResumeViewModel(second);
        Assert.True(resume.Discard());
        await Send(second);

        Assert.True(_receiver.Find("acc", MatchIdText)!.Withdrawn);
        Assert.Equal("match.deleted", _receiver.Find("acc", MatchIdText)!.LastType);
        Assert.False(File.Exists(second.Paths.Session));
        Assert.Empty(second.Outbox.Items);
    }

    [Fact]
    public async Task A_message_that_was_tried_but_never_answered_counts_as_sent_for_the_deletion()
    {
        var first = Run();
        _receiver.Inject(Fault.LoseResponse(), 1, r => r.Method == "POST");
        var match = Play(first, visits: 0);
        await first.Sync.TickAsync();
        match.Dispose();

        var second = Run();
        var queued = second.DiscardMatch(Guid.Parse(MatchIdText), deleteSessionFile: true);

        Assert.True(queued);
        var entry = Assert.Single(second.Outbox.Items);
        Assert.Equal(MatchIdText, entry.MatchId);
    }

    [Fact]
    public async Task Discarding_the_running_match_in_the_game_works_the_same_and_lets_go_of_it()
    {
        var services = Run();
        var match = Play(services);
        await Send(services);
        var main = new MainViewModel();
        main.SetMatch(match);
        main.ConfirmDiscard = () => true;

        Assert.True(main.DiscardMatchCommand.CanExecute(null));
        Assert.True(main.DiscardMatch());
        await Send(services);

        Assert.True(main.HasNoMatch);
        Assert.False(main.DiscardMatchCommand.CanExecute(null));
        Assert.True(_receiver.Find("acc", MatchIdText)!.Withdrawn);
        Assert.False(File.Exists(services.Paths.Session));

        // Nothing of the discarded match is queued or saved any more.
        var count = _receiver.Applied.Count;
        match.Session.EnterScore(10);
        await Send(services);
        Assert.Equal(count, _receiver.Applied.Count);
        Assert.False(File.Exists(services.Paths.Session));
    }

    [Fact]
    public void Saying_no_to_the_question_keeps_the_match()
    {
        var services = Run();
        var match = Play(services);
        var main = new MainViewModel();
        main.SetMatch(match);
        main.ConfirmDiscard = () => false;

        Assert.False(main.DiscardMatch());

        Assert.True(main.HasMatch);
        Assert.True(File.Exists(services.Paths.Session));
    }

    [Fact]
    public void Without_a_confirmation_hook_the_match_is_discarded_at_once()
    {
        var services = Run(configured: false);
        var main = new MainViewModel();
        main.SetMatch(Play(services));

        Assert.True(main.DiscardMatch());
        Assert.True(main.HasNoMatch);
    }

    [Fact]
    public async Task A_finished_match_can_be_deleted_from_the_history_with_a_deletion_for_the_receiver()
    {
        var services = Run();
        var match = Play(services, visits: 0, rules: GameRules.FromFirstTo(1, startScore: 101).Value!);
        foreach (var text in new[] { "60", "45", "41" })
        {
            match.InputText = text;
            match.Submit();
        }

        match.ConfirmCheckout(2);
        await Send(services);
        Assert.Single(services.History.List());
        Assert.Equal("match.completed", _receiver.Find("acc", MatchIdText)!.LastType);

        var queued = services.DiscardMatch(Guid.Parse(MatchIdText), deleteSessionFile: false);
        await Send(services);

        Assert.True(queued);
        Assert.Empty(services.History.List());
        Assert.True(_receiver.Find("acc", MatchIdText)!.Withdrawn);
    }

    [Fact]
    public void The_backup_csv_stays_when_a_match_is_discarded()
    {
        var services = Run(configured: false);
        var match = Play(services, visits: 0, rules: GameRules.FromBestOf(3, startScore: 101).Value!);
        foreach (var text in new[] { "60", "45", "41" })
        {
            match.InputText = text;
            match.Submit();
        }

        match.ConfirmCheckout(2);
        Assert.Single(Directory.GetFiles(services.Paths.CsvDirectory));

        match.Discard();

        Assert.Single(Directory.GetFiles(services.Paths.CsvDirectory));
    }

    // --- Files that cannot be used ---

    [Fact]
    public void A_damaged_session_file_is_set_aside_and_reported_and_nothing_is_asked()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "session.json"), "{ broken");

        var resume = new ResumeViewModel(Run());

        Assert.False(resume.HasSession);
        Assert.Contains("damaged", resume.Problem, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(_dir, "session.json.corrupt")));
        Assert.False(File.Exists(Path.Combine(_dir, "session.json")));
    }

    [Fact]
    public void A_session_file_of_a_newer_version_is_left_alone_and_reported()
    {
        Directory.CreateDirectory(_dir);
        const string newer = "{ \"schema_version\": 9, \"match_id\": \"x\" }";
        File.WriteAllText(Path.Combine(_dir, "session.json"), newer);

        var resume = new ResumeViewModel(Run());

        Assert.False(resume.HasSession);
        Assert.Contains("newer version", resume.Problem, StringComparison.Ordinal);
        Assert.Equal(newer, File.ReadAllText(Path.Combine(_dir, "session.json")));
    }

    // --- The window ---

    [Fact]
    public void The_dialog_shows_the_summary_and_closes_when_the_question_is_answered()
    {
        Play(Run());
        var resume = new ResumeViewModel(Run());
        Exception? failure = null;
        var closed = false;
        var thread = new Thread(() =>
        {
            try
            {
                var window = new Views.ResumeWindow(resume);
                window.Closed += (_, _) => closed = true;
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ContextIdle, new Action(() => { }));
                Assert.Equal("Match in progress found", window.Title);
                Assert.Equal(resume.Summary, ((System.Windows.Controls.TextBlock)window.FindName("SummaryText")).Text);
                window.Show();

                resume.Resume();

                Assert.True(closed);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
    }
}
