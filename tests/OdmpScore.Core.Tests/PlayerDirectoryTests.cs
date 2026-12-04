using OdmpScore.Core.Domain;

namespace OdmpScore.Core.Tests;

public class PlayerDirectoryTests
{
    [Fact]
    public void FindExternalId_matches_by_protocol_identity()
    {
        var directory = new PlayerDirectory([new KnownPlayer("John Smith", "p1")]);

        Assert.Equal("p1", directory.FindExternalId("john  SMITH"));
    }

    [Fact]
    public void FindExternalId_returns_null_for_unknown_names_and_for_entries_without_id()
    {
        var directory = new PlayerDirectory([new KnownPlayer("John Smith", "p1"), new KnownPlayer("Erika", null)]);

        Assert.Null(directory.FindExternalId("Sam Spade"));
        Assert.Null(directory.FindExternalId("Erika"));
        Assert.Null(directory.FindExternalId(null));
        Assert.Null(directory.FindExternalId("  "));
    }

    [Fact]
    public void FindExternalId_takes_the_first_of_two_entries_with_the_same_name()
    {
        var directory = new PlayerDirectory([new KnownPlayer("Max", "a"), new KnownPlayer("max", "b")]);

        Assert.Equal("a", directory.FindExternalId("MAX"));
    }

    [Fact]
    public void FindExternalId_ignores_entries_with_an_invalid_id()
    {
        var directory = new PlayerDirectory(
        [
            new KnownPlayer("Max", "a\tb"),
            new KnownPlayer("Max", ""),
            new KnownPlayer("Max", "good"),
            new KnownPlayer("Erika", new string('x', 81)),
        ]);

        Assert.Equal("good", directory.FindExternalId("Max"));
        Assert.Null(directory.FindExternalId("Erika"));
    }

    [Fact]
    public void Players_keeps_the_input_order_and_skips_entries_with_an_empty_name()
    {
        var directory = new PlayerDirectory([new KnownPlayer("B", null), new KnownPlayer(" ", "x"), new KnownPlayer("A", "a")]);

        Assert.Equal(["B", "A"], directory.Players.Select(p => p.Name));
    }

    [Fact]
    public void Null_entries_are_skipped()
    {
        var directory = new PlayerDirectory([null!, new KnownPlayer("Max", "a")]);
        var extended = directory.With([null!, new KnownPlayer("Erika", "e")]);

        Assert.Equal(["Max"], directory.Players.Select(p => p.Name));
        Assert.Equal(["Max", "Erika"], extended.Players.Select(p => p.Name));
        Assert.Equal("e", extended.FindExternalId("Erika"));
    }

    [Fact]
    public void With_appends_after_the_existing_entries()
    {
        var directory = new PlayerDirectory([new KnownPlayer("Max", "a")]);

        var extended = directory.With([new KnownPlayer("Max", "b"), new KnownPlayer("Erika", "e")]);

        Assert.Equal(["Max", "Max", "Erika"], extended.Players.Select(p => p.Name));
        Assert.Equal("a", extended.FindExternalId("Max"));
        Assert.Equal("e", extended.FindExternalId("Erika"));
        Assert.Single(directory.Players);
    }
}
