using System.Net;
using System.Text;
using Finance.Banks;
using Finance.Banks.FinTs;

namespace Finance.Tests.FinTs;

/// <summary>The one HTTP call to the bank: https only, and an answer is read through a bounded stream (review of phase B, finding 3).</summary>
public sealed class FinTsTransportTests
{
    private sealed class Answer(Func<HttpResponseMessage> make) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(make());
    }

    private static FinTsHttpTransport Transport(Func<HttpResponseMessage> make) => new(new HttpClient(new Answer(make)));

    [Fact]
    public async Task An_answer_is_read_as_base64()
    {
        var transport = Transport(() => new(HttpStatusCode.OK) { Content = new StringContent(Convert.ToBase64String("hello"u8.ToArray()), Encoding.ASCII, "text/plain") });

        Assert.Equal("hello", Encoding.ASCII.GetString(await transport.SendAsync(new("https://bank.example/fints"), [1], default)));
    }

    [Fact]
    public async Task An_answer_larger_than_the_limit_is_refused_as_a_transport_failure_without_being_read_to_its_end()
    {
        var transport = Transport(() => new(HttpStatusCode.OK) { Content = new StringContent(new string('A', BoundedBody.Max + 4), Encoding.ASCII, "text/plain") });

        var e = await Assert.ThrowsAsync<FinTsException>(() => transport.SendAsync(new("https://bank.example/fints"), [1], default));

        Assert.Equal("transport_too_large", e.Code);
        Assert.Equal("bank.provider_unavailable", FinTsFailure.From(e).Code);          // it says what any other transport failure says
    }
}
