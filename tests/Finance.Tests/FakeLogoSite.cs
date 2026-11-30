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

    public IReadOnlyList<string> Asked { get { lock (_gate) return [.. _asked]; } }
    public PublicHttp Http { get; }

    public FakeLogoSite() => Http = new Fake(this);

    public void Reset() { lock (_gate) { _answers.Clear(); _asked.Clear(); } }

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
            _answers.TryGetValue(request.RequestUri.ToString(), out reply);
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
