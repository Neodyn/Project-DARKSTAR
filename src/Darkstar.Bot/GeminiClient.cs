using System.Net.Http.Headers;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Darkstar;

// Minimal DTOs for the Gemini generateContent REST API.
// Reference: https://ai.google.dev/api/generate-content
internal class GeminiPart
{
    [JsonPropertyName("text")]
    public string? Text { get; set; }

    [JsonPropertyName("inline_data")]
    public GeminiInlineData? InlineData { get; set; }
}

internal class GeminiInlineData
{
    [JsonPropertyName("mime_type")]
    public string MimeType { get; set; } = "";

    [JsonPropertyName("data")]
    public string Data { get; set; } = "";
}

internal class GeminiContent
{
    [JsonPropertyName("parts")]
    public List<GeminiPart> Parts { get; set; } = new();
}

internal class GeminiRequest
{
    [JsonPropertyName("contents")]
    public List<GeminiContent> Contents { get; set; } = new();

    [JsonPropertyName("generationConfig")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GeminiGenerationConfig? GenerationConfig { get; set; }
}

/// <summary>
/// How the model should answer. For transcription: temperature 0, because writing down what was
/// said is not a creative task - the default temperature makes the same recording come back
/// worded differently from one try to the next, and a different wording is a different match.
/// </summary>
internal class GeminiGenerationConfig
{
    [JsonPropertyName("temperature")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Temperature { get; set; }

    [JsonPropertyName("responseMimeType")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ResponseMimeType { get; set; }

    [JsonPropertyName("responseSchema")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, object>? ResponseSchema { get; set; }
}

internal class GeminiResponse
{
    [JsonPropertyName("candidates")]
    public List<GeminiCandidate>? Candidates { get; set; }
}

internal class GeminiCandidate
{
    [JsonPropertyName("content")]
    public GeminiContent? Content { get; set; }
}

/// <summary>
/// Uses the Gemini REST API (generateContent) for both speech-to-text (sending audio directly
/// as inline_data) and reply generation (a plain text prompt).
/// Docs: https://ai.google.dev/gemini-api/docs/generate-content/audio
///
/// Includes basic resilience: transient errors (429/500/502/503/504) are retried a few times
/// with a short delay, and if all retries against the primary model fail, an optional fallback
/// model is tried once before giving up. This matters in practice because the free-tier daily
/// quota can be quite tight (see 429/RESOURCE_EXHAUSTED).
/// </summary>
public sealed class GeminiClient : ISpeechToText, IResponseGenerator
{
    private readonly HttpClient _http;
    private readonly string _apiKey;
    private readonly string _model;
    private readonly string? _fallbackModel;
    private readonly int _maxRetries;
    private readonly int _retryDelayMs;

    private static readonly HashSet<int> RetryableStatusCodes = new() { 429, 500, 502, 503, 504 };

    public GeminiClient(string apiKey, string model = "gemini-2.5-flash", string? fallbackModel = null,
        int maxRetries = 2, int retryDelayMs = 1000)
    {
        _apiKey = apiKey;
        _model = model;
        _fallbackModel = string.IsNullOrWhiteSpace(fallbackModel) ? null : fallbackModel;
        _maxRetries = Math.Max(0, maxRetries);
        _retryDelayMs = Math.Max(0, retryDelayMs);
        _http = new HttpClient { BaseAddress = new Uri("https://generativelanguage.googleapis.com/") };
    }

    public async Task<string> TranscribeAsync(byte[] pcm16Mono48k, CancellationToken token = default)
    {
        if (pcm16Mono48k.Length == 0) return "";

        var wavBytes = WavUtils.WrapPcm16AsWav(pcm16Mono48k, sampleRate: 48000, channels: 1);
        var base64Audio = Convert.ToBase64String(wavBytes);

        var request = new GeminiRequest
        {
            Contents = new List<GeminiContent>
            {
                new()
                {
                    Parts = new List<GeminiPart>
                    {
                        new() { InlineData = new GeminiInlineData { MimeType = "audio/wav", Data = base64Audio } },
                        new() { Text = "Transcribe only the spoken words in this audio file, verbatim. " +
                                        "Respond ONLY with the transcribed text, no quotation marks, no commentary, " +
                                        "no preamble. If no intelligible speech is audible, respond with an empty string." }
                    }
                }
            },
            GenerationConfig = new GeminiGenerationConfig { Temperature = 0 }
        };

        var text = await CallGeminiAsync(request, token);
        return text.Trim();
    }

    public async Task<string> GenerateReplyAsync(string transcribedText, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(transcribedText))
            return "I didn't catch that, please repeat.";

        var request = new GeminiRequest
        {
            Contents = new List<GeminiContent>
            {
                new()
                {
                    Parts = new List<GeminiPart>
                    {
                        new() { Text = "You are a radio assistant on a DCS flight simulator radio frequency. " +
                                        "Respond briefly and clearly, like a professional radio transmission, in English. " +
                                        "Do NOT include any greeting, callsign, or \"this is...\" - just the message content itself, " +
                                        "since that framing is added separately. " +
                                        $"Pilot's message: \"{transcribedText}\"" }
                    }
                }
            }
        };

        var reply = await CallGeminiAsync(request, token);
        return string.IsNullOrWhiteSpace(reply) ? "Understood." : reply.Trim();
    }

    /// <summary>
    /// Transcription AND reply generation in a single Gemini call instead of two separate ones
    /// (TranscribeAsync + GenerateReplyAsync). Halves API usage - important, because the free
    /// daily quota can be fairly tight (see error 429/RESOURCE_EXHAUSTED).
    ///
    /// The same call also says how sure the model is and which request it thinks was meant, which
    /// is what lets the bot ask back instead of guessing (see UnclearRequests). The instruction and
    /// the answer shape live in TranscriptionPrompt, in Core, where the tests can read them.
    ///
    /// hints (from SpeechHints: vocabulary.json plus the names in the running mission) improve
    /// the spelling of names; they never include a request phrase. senderCoalitionLabel ("Blue",
    /// "Red") is context for the free reply only - whether to answer the other coalition at all is
    /// decided in BotService, not by the model.
    /// </summary>
    public async Task<Hearing> TranscribeAndReplyAsync(
        byte[] pcm16Mono48k, IReadOnlyList<string>? hints = null, string? senderCoalitionLabel = null,
        CancellationToken token = default)
    {
        if (pcm16Mono48k.Length == 0) return Hearing.Nothing;

        var wavBytes = WavUtils.WrapPcm16AsWav(pcm16Mono48k, sampleRate: 48000, channels: 1);
        var base64Audio = Convert.ToBase64String(wavBytes);

        var request = new GeminiRequest
        {
            Contents = new List<GeminiContent>
            {
                new()
                {
                    Parts = new List<GeminiPart>
                    {
                        new() { InlineData = new GeminiInlineData { MimeType = "audio/wav", Data = base64Audio } },
                        new() { Text = TranscriptionPrompt.Build(hints, senderCoalitionLabel) }
                    }
                }
            },
            // Temperature 0 for a faithful transcript, and the answer held to a schema so it is
            // JSON in this exact shape every time rather than most of the time.
            GenerationConfig = new GeminiGenerationConfig
            {
                Temperature = 0,
                ResponseMimeType = "application/json",
                ResponseSchema = TranscriptionPrompt.Schema()
            }
        };

        var raw = await CallGeminiAsync(request, token);

        // An empty answer means every attempt failed. It used to come back as the reply
        // "Understood." - which the bot then said to a pilot whose request had not been read at
        // all. Nothing at all now, so the pilot is asked to repeat instead.
        if (string.IsNullOrWhiteSpace(raw)) return Hearing.Nothing;

        var hearing = Hearing.Parse(raw);
        if (hearing.Transcript.Length == 0 && hearing.Reply.Length > 0 && !raw.TrimStart().StartsWith("{", StringComparison.Ordinal))
            Logger.Log($"[Gemini] The answer was not the expected JSON, using it as the reply: {raw}");
        return hearing;
    }

    /// <summary>
    /// Tries the primary model first, retrying transient errors (429/5xx) up to _maxRetries
    /// times with a short delay between attempts. If the primary model is still failing
    /// afterward and a fallback model is configured (GeminiFallbackModel in config.json), tries
    /// that once before giving up entirely. Non-retryable errors (e.g. 400 bad request, 401/403
    /// auth problems) fail immediately without wasting retries.
    /// </summary>
    private async Task<string> CallGeminiAsync(GeminiRequest request, CancellationToken token)
    {
        var modelsToTry = new List<string> { _model };
        if (_fallbackModel != null && !string.Equals(_fallbackModel, _model, StringComparison.OrdinalIgnoreCase))
            modelsToTry.Add(_fallbackModel);

        for (int modelIndex = 0; modelIndex < modelsToTry.Count; modelIndex++)
        {
            var model = modelsToTry[modelIndex];
            var isLastModel = modelIndex == modelsToTry.Count - 1;

            for (int attempt = 0; attempt <= _maxRetries; attempt++)
            {
                var (success, text, statusCode, body) = await TryCallModelAsync(model, request, token);
                if (success) return text;

                bool isRetryable = RetryableStatusCodes.Contains(statusCode);
                bool hasRetriesLeft = attempt < _maxRetries;

                if (isRetryable && hasRetriesLeft)
                {
                    Logger.Log($"[Gemini] {statusCode} from model '{model}' (attempt {attempt + 1}/{_maxRetries + 1}), retrying in {_retryDelayMs}ms...");
                    await Task.Delay(_retryDelayMs, token);
                    continue;
                }

                var giveUpOnModel = !isRetryable || !hasRetriesLeft;
                if (giveUpOnModel)
                {
                    var nextStep = isLastModel ? "giving up" : $"trying fallback model '{modelsToTry[modelIndex + 1]}'";
                    Logger.Log($"[Gemini] Error {statusCode} from model '{model}': {body} - {nextStep}.");
                    break; // move on to the next model (if any)
                }
            }
        }

        return "";
    }

    private async Task<(bool Success, string Text, int StatusCode, string Body)> TryCallModelAsync(
        string model, GeminiRequest request, CancellationToken token)
    {
        var json = JsonSerializer.Serialize(request);
        using var content = new StringContent(json, Encoding.UTF8);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        var url = $"v1beta/models/{model}:generateContent?key={_apiKey}";

        using var response = await _http.PostAsync(url, content, token);
        var responseBody = await response.Content.ReadAsStringAsync(token);
        var statusCode = (int)response.StatusCode;

        if (!response.IsSuccessStatusCode)
            return (false, "", statusCode, responseBody);

        var parsed = JsonSerializer.Deserialize<GeminiResponse>(responseBody);
        var text = parsed?.Candidates?.FirstOrDefault()?.Content?.Parts?.FirstOrDefault(p => p.Text != null)?.Text;
        return (true, text ?? "", statusCode, responseBody);
    }
}
