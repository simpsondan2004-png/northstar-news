namespace Northstar.Api.Images;

/// <summary>Process-wide back-off state for Wikimedia (set after a 429/503, honoured by every later enrichment run).</summary>
public sealed class WikimediaThrottle(TimeProvider time)
{
    private long _untilTicks; // UTC ticks; 0 = not backed off
    private int _warnedNoContact;

    public DateTimeOffset? Until => Interlocked.Read(ref _untilTicks) is > 0 and var t ? new DateTimeOffset(t, TimeSpan.Zero) : null;

    public bool IsBackedOff => Until is { } u && time.GetUtcNow() < u;

    public void BackOffFor(TimeSpan delay) =>
        Interlocked.Exchange(ref _untilTicks, (time.GetUtcNow() + delay).UtcTicks);

    /// <summary>True exactly once; used to log the missing-contact warning a single time.</summary>
    public bool ClaimNoContactWarning() => Interlocked.Exchange(ref _warnedNoContact, 1) == 0;
}

public sealed class WikimediaOptions
{
    public int RequestDelayMs { get; set; } = 1000;
    public int BudgetSeconds { get; set; } = 120;
    public string Contact { get; set; } = "";
    public bool IsDevelopment { get; set; }
    /// <summary>Headline search on Commons; off by default (the full-headline query rarely matches and the old cache holds junk).</summary>
    public bool SearchEnabled { get; set; }

    public bool HasContact => !string.IsNullOrWhiteSpace(Contact);
    /// <summary>Enrichment runs only with a contact, or in Development.</summary>
    public bool Enabled => HasContact || IsDevelopment;
    public string UserAgent => HasContact
        ? $"Northstar/1.0 ({Contact.Trim()}) .NET-HttpClient"
        : "Northstar/1.0 (development) .NET-HttpClient";
}
