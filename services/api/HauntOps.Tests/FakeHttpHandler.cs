using System.Net;

namespace HauntOps.Tests;

/// <summary>Answers outbound HTTP calls in tests and records them. Never reaches the network.</summary>
public sealed class FakeHttpHandler : HttpMessageHandler
{
    private readonly object _lock = new();
    private Func<HttpRequestMessage, HttpResponseMessage> _respond = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);

    public List<HttpRequestMessage> Requests { get; } = [];

    public void Respond(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        lock (_lock)
        {
            _respond = respond;
            Requests.Clear();
        }
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            Requests.Add(request);
            return Task.FromResult(_respond(request));
        }
    }

    // Shared across HttpClient instances created by the factory, so it must survive their disposal.
    protected override void Dispose(bool disposing) { }
}
