using System.Net;
using System.Net.Http.Headers;
using LabelPrinter.Services;
using Xunit;

namespace LabelPrinter.Tests;

public class CainiaoTemplateFetcherTests
{
    private sealed class FakeServer : HttpMessageHandler
    {
        public string Body = "<page v=\"1\"/>";
        public string ETag = "\"v1\"";
        public bool Down;
        public HttpStatusCode? Status;
        public bool BreakBody;
        public readonly List<HttpRequestMessage> Requests = new();

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            if (Down)
                throw new HttpRequestException("connection refused");
            if (Status is { } status)
                return new HttpResponseMessage(status);
            if (request.Headers.IfNoneMatch.Any(t => t.Tag == ETag) && !BreakBody)
                return new HttpResponseMessage(HttpStatusCode.NotModified);
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = BreakBody ? new StreamContent(new BrokenStream()) : new StringContent(Body)
            };
            response.Headers.ETag = new EntityTagHeaderValue(ETag);
            return response;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(Send(request, cancellationToken));
    }

    /// <summary>A body that drops mid-transfer.</summary>
    private sealed class BrokenStream : MemoryStream
    {
        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("connection reset");
        public override int Read(Span<byte> buffer) => throw new IOException("connection reset");
    }

    [Fact]
    public void A_body_cut_off_mid_download_falls_back_to_the_stored_copy()
    {
        var server = new FakeServer();
        var fetcher = new CainiaoTemplateFetcher(new HttpClient(server));
        const string url = "http://b.fbdshipping.com/t.template";
        fetcher.Fetch(url);

        server.BreakBody = true;

        Assert.Equal("<page v=\"1\"/>", fetcher.Fetch(url));
    }

    [Fact]
    public void A_real_answer_from_the_server_is_not_hidden_by_the_stored_copy()
    {
        var server = new FakeServer();
        var fetcher = new CainiaoTemplateFetcher(new HttpClient(server));
        const string url = "http://b.fbdshipping.com/t.template";
        fetcher.Fetch(url);

        server.Status = HttpStatusCode.NotFound;
        Assert.Throws<HttpRequestException>(() => fetcher.Fetch(url));

        server.Status = null;
        server.ETag = "\"big\"";
        server.Body = new string('x', (int)CainiaoTemplateFetcher.MaxTemplateBytes + 1);
        Assert.Throws<InvalidOperationException>(() => fetcher.Fetch(url));
    }

    [Fact]
    public void An_unchanged_template_is_revalidated_and_a_changed_one_is_picked_up_at_once()
    {
        var server = new FakeServer();
        var fetcher = new CainiaoTemplateFetcher(new HttpClient(server));
        const string url = "http://b.fbdshipping.com/t.template";

        Assert.Equal("<page v=\"1\"/>", fetcher.Fetch(url));
        Assert.Equal("<page v=\"1\"/>", fetcher.Fetch(url));            // 304 → stored copy
        Assert.Equal("\"v1\"", server.Requests[1].Headers.IfNoneMatch.Single().Tag);

        server.Body = "<page v=\"2\"/>";                                 // 魔方 edits the template
        server.ETag = "\"v2\"";
        Assert.Equal("<page v=\"2\"/>", fetcher.Fetch(url));
    }

    [Fact]
    public void A_stored_copy_is_used_while_the_server_is_unreachable()
    {
        var server = new FakeServer();
        var logs = new List<string>();
        var fetcher = new CainiaoTemplateFetcher(new HttpClient(server), logs.Add);
        const string url = "http://b.fbdshipping.com/t.template";
        fetcher.Fetch(url);

        server.Down = true;

        Assert.Equal("<page v=\"1\"/>", fetcher.Fetch(url));
        Assert.Contains(logs, l => l.Contains("stored copy") && l.Contains(url));
        Assert.Throws<HttpRequestException>(() => fetcher.Fetch("http://b.fbdshipping.com/other.template"));
    }
}
