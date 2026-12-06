using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using VoiceAgentStudio.Application.Common.Interfaces;

namespace VoiceAgentStudio.Infrastructure.AI;

/// <summary>
/// Google Gemini provider using the REST API with Server-Sent Events streaming.
/// Modelo por defecto: gemini-3.5-flash-lite (el free tier de gemini-3.5-flash solo admite 20 peticiones al día).
/// </summary>
public class GeminiProvider : IAiProvider
{
    public string ProviderName => "Gemini";

    private readonly HttpClient _httpClient;
    private readonly string _apiKey;
    private const string BaseUrl =
        "https://generativelanguage.googleapis.com/v1beta/models";

    public GeminiProvider(IHttpClientFactory httpClientFactory, IConfiguration config)
    {
        _httpClient = httpClientFactory.CreateClient("Gemini");
        _apiKey = config["Gemini:ApiKey"]
            ?? throw new InvalidOperationException("Gemini:ApiKey not configured.");
    }

    public async IAsyncEnumerable<string> StreamCompletionAsync(
        AiCompletionRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var model = string.IsNullOrWhiteSpace(request.ModelName) ? "gemini-3.5-flash-lite" : request.ModelName;
        var url = $"{BaseUrl}/{model}:streamGenerateContent?alt=sse";
        var body = BuildRequestBody(request);
        var content = new StringContent(
            JsonSerializer.Serialize(body),
            Encoding.UTF8,
            "application/json");

        var httpRequest = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
        // La clave va en cabecera y no en la URL, para que no quede en los logs de HttpClient
        httpRequest.Headers.Add("x-goog-api-key", _apiKey);

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(
                httpRequest,
                HttpCompletionOption.ResponseHeadersRead,
                ct);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Gemini HTTP request failed: {ex.Message}", ex);
        }

        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync(ct);
            throw new InvalidOperationException(
                $"Gemini API error {(int)response.StatusCode}: {error}");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);

        while (!reader.EndOfStream && !ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct);
            if (line is null) continue;

            // SSE lines start with "data: "
            if (!line.StartsWith("data: ")) continue;

            var json = line["data: ".Length..].Trim();
            if (string.IsNullOrEmpty(json)) continue;

            var token = ExtractTextToken(json);
            if (token is not null)
                yield return token;
        }
    }

    // ── Helpers ──────────────────────────────────────────────────────

    private static object BuildRequestBody(AiCompletionRequest request)
    {
        // Convert messages: Gemini uses "user" / "model" (not "assistant")
        var contents = request.Messages.Select(m => new
        {
            role = m.Role == "assistant" ? "model" : "user",
            parts = new[] { new { text = m.Content } }
        }).ToList();

        return new
        {
            systemInstruction = new
            {
                parts = new[] { new { text = request.SystemPrompt } }
            },
            contents,
            generationConfig = BuildGenerationConfig(request)
        };
    }

    private static Dictionary<string, object> BuildGenerationConfig(AiCompletionRequest request)
    {
        var config = new Dictionary<string, object>
        {
            ["temperature"] = request.Temperature,
            ["maxOutputTokens"] = request.MaxTokens
        };

        // Los modelos Gemini 3 razonan por defecto y esos tokens cuentan dentro de maxOutputTokens:
        // con el límite del agente la respuesta salía cortada. Para un agente conversacional basta
        // el nivel mínimo de razonamiento.
        // Sin modelo se usa gemini-3.5-flash-lite, que también razona
        if (string.IsNullOrWhiteSpace(request.ModelName)
            || request.ModelName.StartsWith("gemini-3", StringComparison.OrdinalIgnoreCase))
            config["thinkingConfig"] = new { thinkingLevel = "minimal" };

        return config;
    }

    private static string? ExtractTextToken(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (!root.TryGetProperty("candidates", out var candidates)) return null;
            if (candidates.GetArrayLength() == 0) return null;

            var firstCandidate = candidates[0];
            if (!firstCandidate.TryGetProperty("content", out var content)) return null;
            if (!content.TryGetProperty("parts", out var parts)) return null;
            if (parts.GetArrayLength() == 0) return null;

            var text = parts[0].GetProperty("text").GetString();
            return string.IsNullOrEmpty(text) ? null : text;
        }
        catch
        {
            return null; // Ignore malformed chunks
        }
    }
}
