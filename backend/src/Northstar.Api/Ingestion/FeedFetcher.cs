namespace Northstar.Api.Ingestion;

public sealed class FeedFetcherOptions
{
    /// <summary>Delay before attempt n+1 is n * RetryBaseDelay (2 s, then 4 s). Zero in tests.</summary>
    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromSeconds(2);
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(15);
    public int MaxAttempts { get; set; } = 3;
    public long MaxBodyBytes { get; set; } = 10 * 1024 * 1024;
}

public sealed record FeedFetchResult(IReadOnlyList<ParsedItem>? Items, string? Error)
{
    public bool Ok => Items is not null;
}

/// <summary>Port of northstar.mjs pull(): fetch + parse with retries. Never throws except on caller cancellation.</summary>
public sealed class FeedFetcher(HttpClient http, FeedFetcherOptions options, ILogger<FeedFetcher> log)
{
    public async Task<FeedFetchResult> FetchAsync(string url, CancellationToken ct)
    {
        var error = "unknown error";
        for (var attempt = 1; attempt <= options.MaxAttempts; attempt++)
        {
            try
            {
                var xml = await GetBodyAsync(url, ct);
                return new FeedFetchResult(FeedParser.Parse(xml), null);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception e)
            {
                error = e is OperationCanceledException
                    ? $"timeout after {options.AttemptTimeout.TotalSeconds:0}s"
                    : e.Message;
                log.LogDebug("Feed {Url} attempt {Attempt} failed: {Error}", url, attempt, error);
            }
            if (attempt < options.MaxAttempts) await Task.Delay(options.RetryBaseDelay * attempt, ct);
        }
        return new FeedFetchResult(null, error);
    }

    private async Task<string> GetBodyAsync(string url, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(options.AttemptTimeout);
        using var res = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        if (!res.IsSuccessStatusCode) throw new HttpRequestException("HTTP " + (int)res.StatusCode);
        if (res.Content.Headers.ContentLength > options.MaxBodyBytes) throw new InvalidOperationException("response too large");

        await using var stream = await res.Content.ReadAsStreamAsync(cts.Token);
        using var ms = new MemoryStream();
        var buf = new byte[81920];
        int n;
        while ((n = await stream.ReadAsync(buf, cts.Token)) > 0)
        {
            if (ms.Length + n > options.MaxBodyBytes) throw new InvalidOperationException("response too large");
            ms.Write(buf, 0, n);
        }
        return System.Text.Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
    }
}
