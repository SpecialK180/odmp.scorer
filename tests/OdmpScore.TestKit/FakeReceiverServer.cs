using System.Net;
using System.Net.Sockets;

namespace OdmpScore.TestKit;

/// <summary>
/// The <see cref="FakeReceiver"/> as a real HTTP server on the loopback address.
/// Plain http: the sender allows it for localhost in debug builds only. A lost answer closes the connection without a reply; the
/// <see cref="ReceiverResponse.Delay"/> of a fault is not slept (the tests have no real time to waste).
/// </summary>
public sealed class FakeReceiverServer : IDisposable
{
    private readonly FakeReceiver _receiver;
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _stop = new();
    private Task? _loop;

    /// <param name="receiver">The receiver that answers.</param>
    /// <param name="port">The port, or 0 for a free one.</param>
    public FakeReceiverServer(FakeReceiver receiver, int port = 0)
    {
        ArgumentNullException.ThrowIfNull(receiver);
        _receiver = receiver;
        Port = port == 0 ? FreePort() : port;
        BaseUri = new Uri($"http://localhost:{Port}/");
        _listener.Prefixes.Add(BaseUri.AbsoluteUri);
    }

    public int Port { get; }

    /// <summary>The base URL for the sender (<c>http://localhost:port/</c>).</summary>
    public Uri BaseUri { get; }

    /// <summary>Number of requests answered or dropped so far.</summary>
    public int RequestCount { get; private set; }

    /// <summary>Starts listening.</summary>
    public void Start()
    {
        _listener.Start();
        _loop = Task.Run(Loop);
    }

    public void Dispose()
    {
        _stop.Cancel();
        try
        {
            _listener.Close();
        }
        catch (ObjectDisposedException)
        {
            // Already closed.
        }

        try
        {
            _loop?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
            // The loop ends with an error when the listener closes.
        }

        _stop.Dispose();
    }

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private async Task Loop()
    {
        while (!_stop.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                return;
            }

            await Serve(context).ConfigureAwait(false);
        }
    }

    private async Task Serve(HttpListenerContext context)
    {
        using var body = new MemoryStream();
        await context.Request.InputStream.CopyToAsync(body).ConfigureAwait(false);
        var request = new ReceiverRequest(
            context.Request.HttpMethod,
            context.Request.Url!.PathAndQuery,
            context.Request.Headers["Authorization"],
            body.ToArray());

        var response = _receiver.Handle(request);
        RequestCount++;
        if (response.Lost)
        {
            context.Response.Abort();
            return;
        }

        context.Response.StatusCode = response.Status;
        if (response.RetryAfter is { } seconds)
        {
            context.Response.Headers["Retry-After"] = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        if (response.Body is not null)
        {
            var bytes = new System.Text.UTF8Encoding(false).GetBytes(response.Body);
            context.Response.ContentType = response.ContentType;
            context.Response.ContentLength64 = bytes.Length;
            await context.Response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        }

        context.Response.Close();
    }
}
