using System.Net;

namespace HauntOps.Tests;

/// <summary>Answers outbound HTTP calls in tests and records them. Never reaches the network.</summary>
public sealed class FakeHttpHandler : HttpMessageHandler
{
    private readonly object _lock = new();
    private Func<HttpRequestMessage, HttpResponseMessage> _respond = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);

    public List<HttpRequestMessage> Requests { get; } = [];

    /// <summary>Request bodies, read when they arrive (the sender disposes the content afterwards). Same order as Requests.</summary>
    public List<string?> Bodies { get; } = [];

    public void Respond(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        lock (_lock)
        {
            _respond = respond;
            Requests.Clear();
            Bodies.Clear();
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        lock (_lock)
        {
            Requests.Add(request);
            Bodies.Add(body);
            return _respond(request);
        }
    }

    // Shared across HttpClient instances created by the factory, so it must survive their disposal.
    protected override void Dispose(bool disposing) { }
}
