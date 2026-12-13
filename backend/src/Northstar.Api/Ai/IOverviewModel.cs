namespace Northstar.Api.Ai;

/// <summary>
/// Raw model output: StopReason is the API stop_reason ("end_turn", "refusal", "max_tokens", ...). Model is the model
/// that actually answered (differs from the requested one when server-side fallback kicked in).
/// </summary>
public sealed record OverviewModelResult(
    string StopReason, string Text, string? Model = null, string? StopCategory = null, string? StopExplanation = null);

/// <summary>Seam over the Anthropic call so tests can substitute a fake.</summary>
public interface IOverviewModel
{
    Task<OverviewModelResult> CompareAsync(string system, string userJson, CancellationToken ct);
}
