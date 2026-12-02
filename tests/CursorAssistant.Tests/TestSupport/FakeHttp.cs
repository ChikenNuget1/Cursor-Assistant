using System.Net;
using System.Text;

namespace CursorAssistant.Tests.TestSupport;

/// <summary>Returns queued responses and records the requests it received.</summary>
internal sealed class FakeHttpHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpResponseMessage>> _responses = new();

    public List<(HttpRequestMessage Request, string Body)> Requests { get; } = [];

    public FakeHttpHandler Respond(HttpStatusCode status, string body, string mediaType = "text/event-stream")
    {
        _responses.Enqueue(() => new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, mediaType) });
        return this;
    }

    public FakeHttpHandler RespondBytes(byte[] body)
    {
        _responses.Enqueue(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add((request, body));
        return _responses.Count > 0
            ? _responses.Dequeue()()
            : new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("no response queued") };
    }
}

/// <summary>Builds server-sent event streams.</summary>
internal static class Sse
{
    public static string Data(params string[] payloads) =>
        string.Concat(payloads.Select(p => $"data: {p}\n\n"));

    public static string Events(params (string Event, string Data)[] events) =>
        string.Concat(events.Select(e => $"event: {e.Event}\ndata: {e.Data}\n\n"));
}
