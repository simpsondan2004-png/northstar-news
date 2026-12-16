namespace Northstar.Api.Ai;

/// <summary>
/// Config under "Anthropic:*". The API key is deliberately not part of this record (so ToString/logging can never
/// expose it); Program passes it straight to AnthropicClient. No key disables the overview feature.
/// </summary>
/// <param name="TimeoutSeconds">
/// Overall app-level budget for one model call. The SDK timeout is per attempt and the SDK retries 2x by default, so
/// the default is (2 + 1) x AttemptTimeoutSeconds.
/// </param>
/// <param name="Effort">Optional low|medium|high|xhigh|max; null leaves the model default.</param>
public sealed record OverviewOptions(
    bool HasApiKey, string Model, int HourlyLimit, int TimeoutSeconds, int MaxTokens, int AttemptTimeoutSeconds, string? Effort)
{
    public const int SdkRetries = 2;
    private static readonly string[] Efforts = ["low", "medium", "high", "xhigh", "max"];

    public bool Enabled => HasApiKey;

    public static OverviewOptions FromConfiguration(IConfiguration c)
    {
        var attempt = c.GetValue("Anthropic:AttemptTimeoutSeconds", 180);
        var effort = c["Anthropic:Effort"];
        if (!string.IsNullOrWhiteSpace(effort) && !Efforts.Contains(effort.Trim(), StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("Anthropic:Effort must be one of low, medium, high, xhigh, max.");
        return new OverviewOptions(
            !string.IsNullOrWhiteSpace(c["Anthropic:ApiKey"]),
            c["Anthropic:Model"] is { Length: > 0 } m ? m : "claude-sonnet-5-5",
            c.GetValue("Anthropic:HourlyLimit", 30),
            c.GetValue("Anthropic:TimeoutSeconds", (SdkRetries + 1) * attempt),
            c.GetValue("Anthropic:MaxTokens", 16000),
            attempt,
            string.IsNullOrWhiteSpace(effort) ? null : effort.Trim().ToLowerInvariant());
    }
}

public sealed class OverviewLimitException() : Exception("Hourly analysis limit reached");

/// <summary>Carries a user-safe message; details are logged, never returned.</summary>
public sealed class OverviewFailedException(string message) : Exception(message);
