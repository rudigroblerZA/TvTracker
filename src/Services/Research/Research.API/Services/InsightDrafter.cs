using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Research.Data;

namespace Research.API.Services;

/// <summary>
/// Drafts the insight with a chat model on Docker Model Runner (<c>Research:ChatEndpoint</c>, an OpenAI-compatible
/// <c>/engines/v1/</c>; <c>Research:ChatModel</c>), from the included sources only, citing them as [n]. It's a draft:
/// a moderator edits and approves it before saving, which is what makes it trustworthy.
/// <list type="bullet">
/// <item><b>Own client, long timeout:</b> on a CPU a small model takes minutes, past the standard resilience
/// handler's 30 s, and a retry would only start it again.</item>
/// <item><b>The model is fetched on first use:</b> Model Runner starts with the catalog's embedding model only. The
/// first draft asks it to pull the chat model if it isn't there (about 400 MB for the default, so that draft takes a
/// few minutes longer); nobody has to pull it by hand after a deploy.</item>
/// <item><b>Reasoning models:</b> Qwen3 is asked not to think (<c>/no_think</c>), and any &lt;think&gt; block is cut.</item>
/// </list>
/// </summary>
public sealed partial class InsightDrafter(IConfiguration config, IHttpClientFactory clients, ILogger<InsightDrafter> logger)
{
    /// <summary>
    /// Characters of each source the model reads; small models lose the thread in long prompts.
    /// </summary>
    private const int PerSource = 1500;

    /// <summary>
    /// The named client for Model Runner (<see cref="ExternalSources.AddExternalSources"/>): ten minutes, one try.
    /// </summary>
    public const string HttpClientName = "model-runner";

    private HttpClient Http => clients.CreateClient(HttpClientName);

    public string Model => config["Research:ChatModel"] is { Length: > 0 } model ? model : "ai/qwen3:0.6B-Q4_K_M";

    // The model this process has seen on the server, so only the first draft asks.
    private static string? pulled;

    /// <summary>
    /// Makes sure Model Runner has the chat model, pulling it if not (its own API, at the root beside the
    /// OpenAI-compatible <c>/engines/v1/</c>). Returns what went wrong, or null.
    /// </summary>
    private async Task<string?> EnsurePulledAsync(string endpoint, CancellationToken ct)
    {
        if (pulled == Model)
        {
            return null;
        }
        var root = new Uri(new Uri(endpoint), "/");
        using (var check = await Http.GetAsync(new Uri(root, $"models/{Model}"), ct))
        {
            if (check.IsSuccessStatusCode)
            {
                pulled = Model;
                return null;
            }
        }

        PullingModel(logger, Model);
        using var pull = await Http.PostAsJsonAsync(new Uri(root, "models/create"), new { from = Model }, ct);
        // Progress streams one JSON object a line, ending with "success" or "error"; Model Runner HTML-escapes the quotes.
        var body = System.Net.WebUtility.HtmlDecode(await pull.Content.ReadAsStringAsync(ct));
        if (!pull.IsSuccessStatusCode || !body.Contains("\"type\":\"success\"", StringComparison.Ordinal))
        {
            var last = body.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";
            PullFailed(logger, Model, (int)pull.StatusCode, Text.Clip(last, 300));
            return $"The model server couldn't fetch {Model}. Check the machine can reach Docker Hub, or write the insight by hand.";
        }

        ModelPulled(logger, Model);
        pulled = Model;
        return null;
    }

    /// <returns>The draft, or the reason there's none.</returns>
    public async Task<(string? Draft, string? Problem)> DraftAsync(string showTitle, IReadOnlyList<(int Number, ResearchSource Source)> sources, CancellationToken ct)
    {
        if (config["Research:ChatEndpoint"] is not { Length: > 0 } endpoint)
        {
            return (null, "No model server is configured (Research:ChatEndpoint). Write the insight by hand.");
        }
        if (sources.Count == 0)
        {
            return (null, "Include at least one source to draft from.");
        }

        var prompt = new StringBuilder($"Series: {showTitle}\n\nSources:\n");
        foreach (var (number, source) in sources)
        {
            prompt.Append(CultureInfo.InvariantCulture, $"[{number}] {source.Title} ({source.Url})\n{Text.Clip(source.Excerpt, PerSource)}\n\n");
        }
        prompt.Append("Write the insight now.");
        if (Model.Contains("qwen3", StringComparison.OrdinalIgnoreCase))
        {
            prompt.Append(" /no_think");
        }

        var request = new
        {
            model = Model,
            temperature = 0.3,
            max_tokens = 600,
            messages = new object[]
            {
                new
                {
                    role = "system",
                    content = "You write short insights about TV series for the editors of a TV tracking app. Use only facts from the "
                        + "numbered sources, and put the source number in brackets, like [1], after each sentence it supports. Say what "
                        + "the series is, who made it, how it was received and what makes it distinctive. No spoilers past the premise. "
                        + "120 to 200 words of plain text, no headings or lists."
                },
                new { role = "user", content = prompt.ToString() }
            }
        };

        try
        {
            if (await EnsurePulledAsync(endpoint, ct) is { } notFetched)
            {
                return (null, notFetched);
            }

            using var response = await Http.PostAsJsonAsync(new Uri(new Uri(endpoint.TrimEnd('/') + "/"), "chat/completions"), request, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                DraftRefused(logger, (int)response.StatusCode, Text.Clip(body, 300));
                return (null, $"The model server answered {(int)response.StatusCode}. Write the insight by hand, or try again.");
            }

            using var json = JsonDocument.Parse(body);
            var text = json.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";
            text = Think().Replace(text, "").Trim();
            return text.Length == 0 ? (null, "The model returned nothing.") : (text, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
        {
            DraftFailed(logger, ex, showTitle);
            return (null, $"The model server didn't answer ({ex.Message}).");
        }
    }

    [GeneratedRegex(@"(?s)<think>.*?(</think>|$)")]
    private static partial Regex Think();

    [LoggerMessage(Level = LogLevel.Information, Message = "Pulling chat model {Model} into Docker Model Runner for the first draft")]
    private static partial void PullingModel(ILogger logger, string model);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Model Runner couldn't pull {Model} ({Status}): {Last}")]
    private static partial void PullFailed(ILogger logger, string model, int status, string last);

    [LoggerMessage(Level = LogLevel.Information, Message = "Pulled chat model {Model}")]
    private static partial void ModelPulled(ILogger logger, string model);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Model Runner refused a draft ({Status}): {Body}")]
    private static partial void DraftRefused(ILogger logger, int status, string body);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Drafting an insight for {Show} failed")]
    private static partial void DraftFailed(ILogger logger, Exception exception, string show);
}
