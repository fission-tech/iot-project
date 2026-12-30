using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Diagnostics.Lab;

sealed class ChatModel
{
    readonly HttpClient http;
    readonly Uri endpoint;
    readonly string model;
    readonly string? apiKey;

    public bool IsCloud => apiKey is not null;

    public ChatModel(HttpClient http, IConfiguration config)
    {
        this.http = http;
        switch (config["Lab:ModelProvider"]?.ToLowerInvariant() ?? "groq")
        {
            case "local":
                endpoint = new Uri(new Uri(config["Lab:ModelUrl"] ?? "http://127.0.0.1:11439"), "v1/chat/completions");
                model = config["Lab:Model"] ?? "lab-model";
                break;
            case "groq":
                endpoint = new Uri("https://api.groq.com/openai/v1/chat/completions");
                model = config["Lab:Model"] ?? "openai/gpt-oss-20b";
                apiKey = Environment.GetEnvironmentVariable("GROQ_API_KEY")?.Trim();
                if (string.IsNullOrEmpty(apiKey))
                    throw new InvalidOperationException("Set GROQ_API_KEY in the assistant process environment to use Groq.");
                break;
            default:
                throw new InvalidOperationException("Lab:ModelProvider must be local or groq.");
        }
    }

    public async Task<JsonElement> Complete(object messages, double temperature, int maxTokens, CancellationToken ct,
        object? tools = null, string? toolChoice = null)
    {
        var payload = new Dictionary<string, object> {
            ["model"] = model, ["messages"] = messages, ["temperature"] = temperature, ["stream"] = false,
            [IsCloud ? "max_completion_tokens" : "max_tokens"] = maxTokens
        };
        if (IsCloud && model.StartsWith("openai/gpt-oss-", StringComparison.Ordinal))
            payload["reasoning_effort"] = "low";
        if (tools is not null)
        {
            payload["tools"] = tools;
            payload["tool_choice"] = toolChoice!;
            payload["parallel_tool_calls"] = false;
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = JsonContent.Create(payload) };
        if (apiKey is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        using var response = await http.SendAsync(request, ct);
        if (IsCloud && response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var wait = response.Headers.RetryAfter?.Delta;
            throw new GroqRequestException(429, "The AI service has reached its limit for now. "+(wait is { TotalMinutes: > 1 } w ? $"Please try again in about {Math.Ceiling(w.TotalMinutes):0} minutes." : "Please try again in a minute."), wait);
        }
        if (IsCloud && response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new GroqRequestException(503, "Groq rejected the assistant credentials or model access. Check the server configuration.");
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty("choices", out var choices) ||
            choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0 ||
            choices[0].ValueKind != JsonValueKind.Object || !choices[0].TryGetProperty("message", out var message) ||
            message.ValueKind != JsonValueKind.Object ||
            message.TryGetProperty("content", out var content) && content.ValueKind is not (JsonValueKind.String or JsonValueKind.Null) ||
            message.TryGetProperty("tool_calls", out var calls) && calls.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Model returned an invalid message.");
        if (choices[0].TryGetProperty("finish_reason", out var finish))
        {
            if (finish.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                throw new InvalidDataException("Invalid model finish reason.");
            if (finish.GetString() == "length")
                throw new InvalidDataException("Model response was truncated.");
        }
        return message;
    }
}

sealed class GroqRequestException(int status, string message, TimeSpan? retryAfter = null) : Exception(message)
{
    public TimeSpan? RetryAfter { get; } = retryAfter;
    public int Status { get; } = status;
}
