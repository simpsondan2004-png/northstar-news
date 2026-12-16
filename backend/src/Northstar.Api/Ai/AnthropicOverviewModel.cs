using System.Text;
using System.Text.Json;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;

namespace Northstar.Api.Ai;

/// <summary>Production IOverviewModel backed by the official Anthropic SDK (beta Messages API).</summary>
public sealed class AnthropicOverviewModel(AnthropicClient client, OverviewOptions options, ILogger<AnthropicOverviewModel> log)
    : IOverviewModel
{
    private const string FallbackBeta = "server-side-fallback-2026-07-01";

    private static readonly Dictionary<string, JsonElement> Schema =
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(OverviewPrompt.SchemaJson)!;

    public async Task<OverviewModelResult> CompareAsync(string system, string userJson, CancellationToken ct)
    {
        try
        {
            var config = new BetaOutputConfig
            {
                Format = new BetaJsonOutputFormat { Schema = Schema },
                Effort = options.Effort is null ? null : Enum.Parse<Effort>(options.Effort, ignoreCase: true),
            };

            var response = await client.Beta.Messages.Create(new MessageCreateParams
            {
                Model = options.Model,
                MaxTokens = options.MaxTokens,
                Betas = [FallbackBeta],
                Fallbacks = new Default(), // server-side refusal fallback
                System = system,
                Messages = [new BetaUserMessageParam { Content = userJson }],
                OutputConfig = config,
            }, ct);

            var text = new StringBuilder();
            foreach (var block in response.Content)
            {
                if (block.TryPickText(out var t)) text.Append(t.Text);
            }
            // Raw() is the plain wire value ("refusal"); ToString() would be the JSON-quoted form.
            return new OverviewModelResult(
                response.StopReason?.Raw() ?? "", text.ToString(), response.Model,
                response.StopDetails?.Category, response.StopDetails?.Explanation);
        }
        catch (AnthropicRateLimitException ex)
        {
            log.LogWarning(ex, "Overview model call was rate limited by the API");
            throw new OverviewFailedException("The analysis service is busy. Try again later.");
        }
        catch (Anthropic5xxException ex)
        {
            log.LogWarning(ex, "Overview model call failed with a server error ({Status})", (int)ex.StatusCode);
            throw new OverviewFailedException("The analysis service is busy, try later.");
        }
        catch (Exception ex) when (ex is AnthropicUnauthorizedException or AnthropicForbiddenException or AnthropicBadRequestException)
        {
            // Our key, permissions or request are wrong: an operator problem, not a transient one.
            log.LogError(ex, "Overview model call was rejected by the API; check Anthropic:ApiKey, Anthropic:Model and the beta header");
            throw new OverviewFailedException("The analysis service failed. Try again later.");
        }
        catch (AnthropicIOException ex)
        {
            log.LogWarning(ex, "Overview model call could not reach the API");
            throw new OverviewFailedException("The analysis service could not be reached. Try again later.");
        }
        catch (AnthropicException ex)
        {
            log.LogWarning(ex, "Overview model call failed");
            throw new OverviewFailedException("The analysis service failed. Try again later.");
        }
    }
}
