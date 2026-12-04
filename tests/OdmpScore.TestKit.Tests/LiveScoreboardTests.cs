using OdmpScore.Core.Domain;
using OdmpScore.Odmp;

namespace OdmpScore.TestKit.Tests;

public class LiveScoreboardTests
{
    private static AppliedMessage Applied(Envelope<MatchDto> message) =>
        new("acc", message.Type, message.Payload.MatchId, message.Payload.Revision, message);

    [Fact]
    public void A_running_match_shows_the_remaining_score_of_every_side()
    {
        var lines = LiveScoreboard.Describe(Applied(TestMessages.Updated(revision: 4)));

        var line = Assert.Single(lines);
        Assert.Contains("Jane Doe 41 : John Smith 56", line);
        Assert.Contains("Legs 0:0, Leg 1", line);
        Assert.StartsWith("r4", line);
    }

    [Fact]
    public void A_running_match_names_the_latest_throw()
    {
        var line = Assert.Single(LiveScoreboard.Describe(Applied(TestMessages.Updated())));

        Assert.Contains("Last: John Smith 45", line);
    }

    [Fact]
    public void Three_sides_are_all_listed()
    {
        var line = Assert.Single(LiveScoreboard.Describe(Applied(TestMessages.Updated(sides: 3))));

        Assert.Contains("Jane Doe 41 : John Smith 56 : Sam Spade 71", line);
    }

    [Fact]
    public void A_match_at_result_level_shows_the_standing_without_remaining_scores()
    {
        var line = Assert.Single(LiveScoreboard.Describe(Applied(TestMessages.Updated(detail: MatchDetail.Result))));

        Assert.Contains("Jane Doe : John Smith", line);
        Assert.Contains("no remaining score", line);
        Assert.Contains("Legs 0:0", line);
    }

    [Fact]
    public void A_won_match_shows_the_winner_and_the_result()
    {
        var lines = LiveScoreboard.Describe(Applied(TestMessages.Completed(revision: 5)));

        Assert.Contains("MATCH OVER: Jane Doe wins 1:0 Legs", lines[0]);
        Assert.Contains("Jane Doe : John Smith", lines[1]);
    }

    [Fact]
    public void A_corrected_match_is_marked()
    {
        var corrected = TestMessages.Completed(type: OdmpTypes.MatchCorrected);

        var lines = LiveScoreboard.Describe(Applied(corrected));

        Assert.Contains("MATCH OVER (corrected): Jane Doe wins", lines[0]);
    }

    [Fact]
    public void A_deleted_match_is_reported()
    {
        var deleted = new AppliedMessage("acc", OdmpTypes.MatchDeleted, TestMessages.MatchId, 7);

        var line = Assert.Single(LiveScoreboard.Describe(deleted));

        Assert.Contains("deleted", line);
        Assert.Contains("6f1d2c9a", line);
    }

    [Fact]
    public void A_message_without_its_content_falls_back_to_type_and_revision()
    {
        var bare = new AppliedMessage("acc", OdmpTypes.MatchUpdated, TestMessages.MatchId, 3);

        var line = Assert.Single(LiveScoreboard.Describe(bare));

        Assert.Contains("match.updated", line);
        Assert.Contains("Revision 3", line);
    }

    [Fact]
    public void The_receiver_keeps_the_message_with_every_applied_one()
    {
        var receiver = new FakeReceiver(new ManualClock());
        receiver.AddToken("secret", "acc");

        receiver.Handle(ReceiverRequest.Post("secret", TestMessages.Bytes(TestMessages.Updated(revision: 1))));

        var applied = Assert.Single(receiver.Applied);
        Assert.Equal(1, applied.Match?.Payload.Revision);
    }
}
