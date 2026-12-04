using OdmpScore.Core;
using OdmpScore.Core.Domain;
using OdmpScore.Odmp;
using OdmpScore.TestKit;

namespace OdmpScore.Storage.Tests;

public sealed class SharedHistoryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "odmpscore-tests-" + Guid.NewGuid().ToString("N"));
    private readonly ManualClock _clock = new();

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    private sealed class FixedId(Guid id) : IIdGenerator
    {
        public Guid NewId() => id;
    }

    private string Shared => Path.Combine(_dir, "shared");

    private HistoryStore Local(string board) => new(new StoragePaths(Path.Combine(_dir, board)));

    private SharedHistory Sync(string device, string? folder = null) => new(() => folder ?? Shared, () => device);

    private static Guid IdOf(int n) => Guid.Parse($"6f1d2c9a-3b7e-4a4c-9e21-{n:D12}");

    private MatchSession Finished(int n)
    {
        var session = MatchSession.Create(
            GameRules.FromFirstTo(1, startScore: 101).Value!,
            [Side.Human("Jane Doe").Value!, Side.Human("John Smith").Value!],
            true,
            _clock,
            new FixedId(IdOf(n))).Value!;
        session.Start(0);
        session.EnterScore(60);
        session.EnterScore(45);
        _clock.Advance(TimeSpan.FromMinutes(10));
        session.CheckoutRemaining(2);
        return session;
    }

    private HistoryStore OwnCopy(string device) => new(Path.Combine(Shared, device));

    [Fact]
    public void A_match_filed_locally_is_copied_into_the_folder_of_the_board()
    {
        var local = Local("a");
        var shared = Sync("Board A");
        local.Changed += (_, change) => shared.Apply(change, local);

        local.Add(Finished(1), new MatchMetadata());

        var copy = Assert.Single(OwnCopy("Board A").List());
        Assert.Equal(IdOf(1), copy.MatchId);
        Assert.True(OwnCopy("Board A").Load(IdOf(1), _clock).Match is not null);
    }

    [Fact]
    public void A_match_taken_out_of_the_history_leaves_the_shared_copy_too()
    {
        var local = Local("a");
        var shared = Sync("Board A");
        local.Changed += (_, change) => shared.Apply(change, local);
        local.Add(Finished(1), new MatchMetadata());

        local.Remove(IdOf(1));

        Assert.Empty(OwnCopy("Board A").List());
    }

    [Fact]
    public void PublishAll_copies_what_is_missing_and_leaves_what_is_there()
    {
        var local = Local("a");
        local.Add(Finished(1), new MatchMetadata());
        local.Add(Finished(2), new MatchMetadata());
        var shared = Sync("Board A");

        shared.PublishAll(local);
        shared.PublishAll(local);

        Assert.Equal(2, OwnCopy("Board A").List().Count);
    }

    [Fact]
    public void A_limit_of_the_local_history_does_not_shorten_the_shared_copy()
    {
        var local = Local("a");
        var shared = Sync("Board A");
        local.Changed += (_, change) => shared.Apply(change, local);

        local.Add(Finished(1), new MatchMetadata(), limit: 1);
        local.Add(Finished(2), new MatchMetadata(), limit: 1);

        Assert.Single(local.List());
        Assert.Equal(2, OwnCopy("Board A").List().Count);
    }

    [Fact]
    public void Boards_lists_the_folders_of_all_boards()
    {
        var a = Local("a");
        var b = Local("b");
        a.Add(Finished(1), new MatchMetadata());
        b.Add(Finished(2), new MatchMetadata());
        Sync("Board A").PublishAll(a);
        Sync("Board B").PublishAll(b);

        var boards = Sync("Board A").Boards(out var reachable);

        Assert.True(reachable);
        Assert.Equal(["Board A", "Board B"], boards.Select(x => x.Name));
        Assert.Equal(IdOf(2), Assert.Single(boards[1].History.List()).MatchId);
    }

    [Fact]
    public void A_folder_that_does_not_exist_is_unreachable_and_does_not_disturb_the_local_history()
    {
        var local = Local("a");
        var missing = Path.Combine(_dir, "no", "such", "share");
        var shared = Sync("Board A", missing);

        Assert.Empty(shared.Boards(out var reachable));
        Assert.False(reachable);
        Assert.True(local.Add(Finished(1), new MatchMetadata()).Result.IsSaved);
    }

    [Fact]
    public void Without_a_folder_nothing_is_written_and_nothing_is_read()
    {
        var local = Local("a");
        local.Add(Finished(1), new MatchMetadata());
        var shared = new SharedHistory(() => null, () => "Board A");

        shared.PublishAll(local);

        Assert.False(shared.IsConfigured);
        Assert.Empty(shared.Boards(out var reachable));
        Assert.True(reachable);
        Assert.False(Directory.Exists(Shared));
    }

    [Fact]
    public void A_damaged_file_in_the_folder_of_another_board_is_skipped_and_left_where_it_is()
    {
        var b = Local("b");
        b.Add(Finished(2), new MatchMetadata());
        Sync("Board B").PublishAll(b);
        var folder = Path.Combine(Shared, "Board B");
        var half = Path.Combine(folder, "20250101T000000_" + IdOf(3).ToString("D") + ".json");
        File.WriteAllText(half, "{ \"schema_version\": 1, \"match\": ");

        var board = Sync("Board A").Boards(out _).Single(x => x.Name == "Board B");

        Assert.True(board.History.IsReadOnly);
        Assert.Equal(IdOf(2), Assert.Single(board.History.List()).MatchId);
        Assert.Single(board.History.Snapshots(_clock));
        Assert.True(File.Exists(half));
        Assert.Empty(Directory.GetFiles(folder, "*.corrupt*"));
    }

    [Fact]
    public void A_read_only_history_refuses_to_be_changed()
    {
        var history = HistoryStore.ReadOnly(Path.Combine(Shared, "Board B"));

        Assert.Throws<InvalidOperationException>(() => history.Add(Finished(1), new MatchMetadata()));
        Assert.Throws<InvalidOperationException>(() => history.Remove(IdOf(1)));
        Assert.Throws<InvalidOperationException>(() => history.Import("x.json", []));
    }

    [Fact]
    public void A_board_marks_its_folder_and_a_second_board_with_the_same_name_keeps_out()
    {
        var first = Local("a");
        var second = Local("b");
        first.Add(Finished(1), new MatchMetadata());
        second.Add(Finished(2), new MatchMetadata());
        var ofFirst = new SharedHistory(() => Shared, () => "Board 1", "id-first");
        var ofSecond = new SharedHistory(() => Shared, () => "Board 1", "id-second");

        ofFirst.PublishAll(first);
        ofSecond.PublishAll(second);
        ofSecond.Apply(new HistoryChange(IdOf(1), true, null), second);

        Assert.Equal("id-first", File.ReadAllText(Path.Combine(Shared, "Board 1", SharedHistory.MarkerFileName)));
        Assert.Equal(IdOf(1), Assert.Single(OwnCopy("Board 1").List()).MatchId);
        Assert.False(ofFirst.NameTaken);
        Assert.True(ofSecond.NameTaken);
        Assert.NotNull(ofSecond.LastError);
    }

    [Fact]
    public void A_folder_written_before_folders_were_marked_is_taken_over()
    {
        var local = Local("a");
        local.Add(Finished(1), new MatchMetadata());
        Sync("Board A").PublishAll(local);
        local.Add(Finished(2), new MatchMetadata());
        var marked = new SharedHistory(() => Shared, () => "Board A", "id-a");

        marked.PublishAll(local);

        Assert.False(marked.NameTaken);
        Assert.Equal(2, OwnCopy("Board A").List().Count);
        Assert.Equal("id-a", File.ReadAllText(Path.Combine(Shared, "Board A", SharedHistory.MarkerFileName)));
    }

    [Fact]
    public void The_id_of_the_board_is_made_once_and_then_kept()
    {
        var path = Path.Combine(_dir, "profile", "board.id");

        var first = BoardId.LoadOrCreate(path);
        var again = BoardId.LoadOrCreate(path);

        Assert.Equal(32, first.Length);
        Assert.Equal(first, again);
    }

    [Fact]
    public void Snapshots_read_each_file_once_and_only_changed_files_again()
    {
        var local = Local("a");
        local.Add(Finished(1), new MatchMetadata());
        local.Add(Finished(2), new MatchMetadata());
        var cache = new HistoryReadCache();

        var first = local.Snapshots(_clock, cache);
        var second = local.Snapshots(_clock, cache);

        Assert.Equal(2, first.Count);
        Assert.Equal(2, cache.Count);
        Assert.Same(first[0], second.Single(m => m.Entry.MatchId == first[0].Entry.MatchId));
        Assert.Equal(IdOf(1), first.Single(m => m.Snapshot.MatchId == IdOf(1)).Entry.MatchId);
    }

    [Theory]
    [InlineData("Board A", "Board A")]
    [InlineData("a/b:c", "a_b_c")]
    [InlineData("  ", "scorer")]
    [InlineData("name. ", "name")]
    public void The_folder_name_is_the_device_name_made_safe(string device, string expected) =>
        Assert.Equal(expected, SharedHistory.FolderName(device));
}
