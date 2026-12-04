using OdmpScore.Core.Domain;
using OdmpScore.Odmp;
using OdmpScore.TestKit;

namespace OdmpScore.Sync.Tests;

public sealed class PlayerCreatorTests : IDisposable
{
    private readonly ManualClock _clock = new();
    private readonly FakeReceiver _receiver;
    private readonly List<IDisposable> _disposables = [];

    public PlayerCreatorTests()
    {
        _receiver = new FakeReceiver(_clock);
        _receiver.AddToken("tok", "acc");
    }

    public void Dispose()
    {
        foreach (var d in _disposables)
        {
            d.Dispose();
        }
    }

    private string _token = "tok";

    private PlayerCreator Creator(bool knownCapabilities = true)
    {
        var transport = new OdmpHttpTransport(new HttpClient(Handlers.For(_receiver)), ReceiverEndpoint.Create("https://scores.example/").Value!, () => _token, _clock);
        var caps = new CapabilitiesProvider(_clock, transport, new MemoryStore());
        _disposables.Add(caps);
        if (knownCapabilities)
        {
            Assert.True(caps.RefreshAsync().GetAwaiter().GetResult());
        }

        return new PlayerCreator(transport, caps, _clock, () => new SourceInfo("1.2.3", "board-1"));
    }

    [Fact]
    public async Task A_new_player_is_created_and_comes_back_with_the_id_of_the_receiver()
    {
        var result = await Creator().CreateAsync("  Jane   Doe ");

        Assert.Equal(PlayerCreateStatus.Created, result.Status);
        Assert.Equal("p-1001", result.Player!.Id);
        Assert.Equal("Jane   Doe", result.Player.Name);
        Assert.Equal(OdmpMapper.ClientName, result.Player.Client);
    }

    [Fact]
    public async Task Creating_the_same_player_again_finds_it_instead_of_creating_it_twice()
    {
        var creator = Creator();
        var first = await creator.CreateAsync("Jane Doe");

        var again = await creator.CreateAsync(" jane  DOE");

        Assert.Equal(PlayerCreateStatus.Existing, again.Status);
        Assert.Equal(first.Player!.Id, again.Player!.Id);
        Assert.Equal("Jane Doe", again.Player.Name);
    }

    [Fact]
    public async Task A_name_of_another_player_is_a_conflict_that_names_the_existing_players()
    {
        _receiver.AddPlayer("acc", "John Smith", "p-7");

        var result = await Creator().CreateAsync("john smith");

        Assert.Equal(PlayerCreateStatus.Conflict, result.Status);
        Assert.Equal(OdmpErrorCodes.PlayerConflict, result.Code);
        var existing = Assert.Single(result.Conflicts!);
        Assert.Equal("p-7", existing.Id);
    }

    [Fact]
    public async Task A_name_that_cannot_be_a_player_is_not_sent()
    {
        var result = await Creator().CreateAsync("   ");

        Assert.Equal(PlayerCreateStatus.NotPossible, result.Status);
        Assert.Empty(_receiver.Applied);
    }

    [Fact]
    public async Task A_receiver_that_does_not_list_player_create_is_not_asked()
    {
        _receiver.Capabilities = FakeReceiver.DefaultCapabilities() with { MessageTypes = [OdmpTypes.MatchUpdated, OdmpTypes.MatchCompleted] };
        var creator = Creator();

        Assert.False(creator.IsOffered);
        Assert.Equal(PlayerCreateStatus.NotPossible, (await creator.CreateAsync("Jane Doe")).Status);
    }

    [Fact]
    public async Task Unknown_capabilities_do_not_allow_creating_players()
    {
        var creator = Creator(knownCapabilities: false);

        Assert.False(creator.IsOffered);
        Assert.Equal(PlayerCreateStatus.NotPossible, (await creator.CreateAsync("Jane Doe")).Status);
    }

    [Fact]
    public async Task A_refused_token_is_a_rejection_not_a_creation()
    {
        var creator = Creator();
        _token = "wrong";

        var result = await creator.CreateAsync("Jane Doe");

        Assert.Equal(PlayerCreateStatus.Rejected, result.Status);
        Assert.Equal(OdmpErrorCodes.Unauthorized, result.Code);
    }

    [Fact]
    public async Task A_lost_answer_is_no_answer_and_sending_again_is_safe()
    {
        var creator = Creator();
        _receiver.Inject(Fault.LoseResponse());

        var lost = await creator.CreateAsync("Jane Doe");
        var retry = await creator.CreateAsync("Jane Doe");

        Assert.Equal(PlayerCreateStatus.NoAnswer, lost.Status);
        Assert.Equal(PlayerCreateStatus.Existing, retry.Status);
    }

    [Fact]
    public void The_external_id_is_the_same_for_the_same_player_and_within_80_characters()
    {
        var a = PlayerCreator.ExternalIdFor(PlayerRef.Create("John Smith").Value!);
        var b = PlayerCreator.ExternalIdFor(PlayerRef.Create(" john  SMITH ").Value!);
        var c = PlayerCreator.ExternalIdFor(PlayerRef.Create("Jane Doe").Value!);

        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
        Assert.True(PlayerRef.IsValidExternalId(a));
    }
}
