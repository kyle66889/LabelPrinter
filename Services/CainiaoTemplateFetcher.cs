using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace LabelPrinter.Services;

/// <summary>
/// Downloads 魔方 templates, revalidating what it already has instead of trusting it for a
/// fixed time: each fetch sends If-None-Match / If-Modified-Since, and a 304 reuses the stored
/// text. So a template 魔方 changes at the same URL is picked up on the next fetch, while an
/// unchanged one costs only a tiny round trip. (<see cref="CainiaoTaskResolver"/> still keeps
/// a template for a few seconds so a burst of labels doesn't revalidate it once per label.)
///
/// If the server can't be reached but a copy is stored, the copy is used: an unchanged template
/// is far more likely than one changed during an outage.
/// </summary>
public sealed class CainiaoTemplateFetcher
{
    public const long MaxTemplateBytes = 1024 * 1024;

    private readonly HttpClient _http;
    private readonly Action<string>? _log;
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _cache = new(StringComparer.Ordinal);

    private sealed record Entry(string Text, EntityTagHeaderValue? ETag, DateTimeOffset? LastModified);

    public CainiaoTemplateFetcher(HttpClient http, Action<string>? log = null)
    {
        _http = http;
        _log = log;
    }

    public string Fetch(string url)
    {
        Entry? cached;
        lock (_gate)
            _cache.TryGetValue(url, out cached);

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (cached?.ETag is { } etag)
            request.Headers.IfNoneMatch.Add(etag);
        if (cached?.LastModified is { } lastModified)
            request.Headers.IfModifiedSince = lastModified;

        try
        {
            using var response = _http.Send(request, HttpCompletionOption.ResponseHeadersRead);
            if (response.StatusCode == HttpStatusCode.NotModified && cached is not null)
                return cached.Text;

            if ((int)response.StatusCode >= 500 && cached is not null)
            {
                _log?.Invoke($"魔方-compat: template server returned HTTP {(int)response.StatusCode}; using the stored copy of '{url}'.");
                return cached.Text;
            }

            response.EnsureSuccessStatusCode();
            var text = ReadLimited(response);

            var entry = new Entry(text, response.Headers.ETag, response.Content.Headers.LastModified);
            lock (_gate)
                _cache[url] = entry;
            return text;
        }
        // Network trouble only — while connecting or while reading the body. A 4xx, or a template
        // over the size limit, is a real answer and still fails the job.
        catch (Exception ex) when (cached is not null && IsNetworkFailure(ex))
        {
            _log?.Invoke($"魔方-compat: template server unreachable ({ex.Message}); using the stored copy of '{url}'.");
            return cached.Text;
        }
    }

    private static bool IsNetworkFailure(Exception ex) =>
        ex is IOException or TaskCanceledException
        || (ex is HttpRequestException { StatusCode: null });

    /// <summary>Templates are a few KB; refuse anything over 1 MB instead of buffering it.</summary>
    private static string ReadLimited(HttpResponseMessage response)
    {
        if (response.Content.Headers.ContentLength > MaxTemplateBytes)
            throw new InvalidOperationException($"Template is larger than {MaxTemplateBytes / 1024} KB.");
        using var stream = response.Content.ReadAsStream();
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            ms.Write(buffer, 0, read);
            if (ms.Length > MaxTemplateBytes)
                throw new InvalidOperationException($"Template is larger than {MaxTemplateBytes / 1024} KB.");
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }
}
