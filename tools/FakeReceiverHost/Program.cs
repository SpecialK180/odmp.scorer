using OdmpScore.Core;
using OdmpScore.TestKit;

// FakeReceiverHost: the FakeReceiver of the tests as an HTTP server on localhost, to try the scorer by hand.
//   FakeReceiverHost [port] [token] [account]      (defaults: 8787, dev-token, dev)
// The club has three players with ids (client "odmp-score"); type "+Name=id" or "-Name" and Enter to add or remove one while it runs.
// While the scorer plays, a live scoreboard shows every message: the remaining scores at each update, the outcome at the end.
// In the scorer: address http://localhost:<port>/ (plain http works in debug builds only), the token as printed.
var port = args.Length > 0 && int.TryParse(args[0], out var p) ? p : 8787;
var token = args.Length > 1 ? args[1] : "dev-token";
var account = args.Length > 2 ? args[2] : "dev";

var receiver = new FakeReceiver(new SystemClock());
receiver.AddToken(token, account);
receiver.AddPlayer(account, "Lena Walker", "p-1");
receiver.AddPlayer(account, "Sam Spade", "p-2");
receiver.AddPlayer(account, "Anna Arm", "p-3");

using var server = new FakeReceiverServer(receiver, port);
server.Start();
Console.WriteLine($"FakeReceiverHost listens on {server.BaseUri} (token \"{token}\", account \"{account}\"). Ctrl+C stops it.");

_ = Task.Run(() =>
{
    while (Console.ReadLine() is { } line)
    {
        var text = line.Trim();
        if (text.StartsWith('+') && text.Length > 1)
        {
            var parts = text[1..].Split('=', 2);
            receiver.AddPlayer(account, parts[0].Trim(), parts.Length > 1 ? parts[1].Trim() : null);
            Console.WriteLine($"Player added: {parts[0].Trim()}");
        }
        else if (text.StartsWith('-') && text.Length > 1)
        {
            Console.WriteLine($"Players removed: {receiver.RemovePlayer(account, text[1..].Trim())}");
        }
    }
});

using var quit = new ManualResetEventSlim();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    quit.Set();
};

var shown = 0;
while (!quit.Wait(200))
{
    var applied = receiver.Applied;
    for (; shown < applied.Count; shown++)
    {
        var lines = LiveScoreboard.Describe(applied[shown]);
        Console.WriteLine($"{DateTimeOffset.Now:HH:mm:ss} {lines[0]}");
        foreach (var line in lines.Skip(1))
        {
            Console.WriteLine($"         {line}");
        }
    }
}

internal sealed class SystemClock : IClock
{
    public DateTimeOffset Now => DateTimeOffset.Now;
}
