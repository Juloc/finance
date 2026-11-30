using System.Net;
using Finance.Merchants;

namespace Finance.Tests;

/// <summary>
/// The other side of "Logo holen" for the tests: a handler that answers for any site, so no call ever leaves the machine. A test sets what each address answers;
/// every address that was asked is kept. <see cref="Http"/> is what the app's fetcher is given instead of the real handler (the guarded connection has its own tests).
/// </summary>
public sealed class FakeLogoSite : HttpMessageHandler
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Func<HttpRequestMessage, Task<HttpResponseMessage>>> _answers = new(StringComparer.Ordinal);
    private readonly List<string> _asked = [];
    private readonly List<string> _seen = [];
    private Func<HttpRequestMessage, Task<HttpResponseMessage>>? _everything;

    public IReadOnlyList<string> Asked { get { lock (_gate) return [.. _asked]; } }
    /// <summary>Every request as the other side saw it: method, address, the names and values of the headers and whether a body came (a test of what leaves the machine).</summary>
    public IReadOnlyList<string> Seen { get { lock (_gate) return [.. _seen]; } }
    public PublicHttp Http { get; }

    public FakeLogoSite() => Http = new Fake(this);

    public void Reset() { lock (_gate) { _answers.Clear(); _asked.Clear(); _seen.Clear(); _everything = null; } }

    /// <summary>What every address that has no answer of its own answers (a provider that serves a whole family of addresses).</summary>
    public void AnswerAll(Func<HttpRequestMessage, Task<HttpResponseMessage>> reply) { lock (_gate) _everything = reply; }

    public void Answer(string url, Func<HttpRequestMessage, Task<HttpResponseMessage>> reply) { lock (_gate) _answers[url] = reply; }

    public void Image(string url, byte[] bytes, string type = "image/png") => Answer(url, _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = Body(bytes, type) }));

    public void Redirect(string from, string to, HttpStatusCode status = HttpStatusCode.Found) =>
        Answer(from, _ => Task.FromResult(new HttpResponseMessage(status) { Headers = { Location = new Uri(to, UriKind.RelativeOrAbsolute) } }));

    public static ByteArrayContent Body(byte[] bytes, string type)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new(type);
        return content;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Func<HttpRequestMessage, Task<HttpResponseMessage>>? reply;
        lock (_gate)
        {
            _asked.Add(request.RequestUri!.ToString());
            _seen.Add($"{request.Method} {request.RequestUri} | {string.Join("; ", request.Headers.Select(h => h.Key + "=" + string.Join(",", h.Value)))} | body={(request.Content is null ? "none" : "yes")}");
            if (!_answers.TryGetValue(request.RequestUri.ToString(), out reply)) reply = _everything;
        }
        return reply is null ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)) : reply(request).WaitAsync(ct);
    }

    private sealed class Fake(FakeLogoSite site) : PublicHttp(new DnsAddressResolver())
    {
        public override HttpMessageHandler Create() => new Pass(site);
    }

    /// <summary>The fetcher disposes the handler of every attempt; the site lives on.</summary>
    private sealed class Pass(FakeLogoSite site) : DelegatingHandler(site)
    {
        protected override void Dispose(bool disposing) { }
    }
}
