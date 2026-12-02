using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CursorAssistant.Core.Actions;
using CursorAssistant.Core.Conversation;

namespace CursorAssistant.Models;

/// <summary>Settings for an OpenAI-compatible Chat Completions endpoint.</summary>
/// <param name="Provider">Display name, also used to match replayable payloads (e.g. "DeepSeek").</param>
/// <param name="BaseUrl">For example <c>https://api.deepseek.com</c>.</param>
/// <param name="ReasoningEffort">DeepSeek thinking control: <c>none</c> (off), <c>low</c>, <c>high</c>, or null to send nothing.</param>
/// <param name="SupportsImages">Whether the model accepts image input; if not, images are replaced by a short note.</param>
public sealed record OpenAiCompatibleOptions(
    string Provider,
    string BaseUrl,
    string Model,
    string ApiKey,
    int MaxTokens = 8192,
    string? ReasoningEffort = null,
    bool SupportsImages = true);

/// <summary>
/// Streaming Chat Completions client for DeepSeek and other OpenAI-compatible services, written
/// directly on <see cref="HttpClient"/> so provider-specific fields such as <c>reasoning_content</c>
/// survive the round trip.
/// </summary>
public sealed class OpenAiCompatibleChatModel : IChatModel
{
    private static readonly int[] RetryDelaysMs = [600, 1800];
    private readonly HttpClient _http;
    private readonly OpenAiCompatibleOptions _options;

    public OpenAiCompatibleChatModel(HttpClient http, OpenAiCompatibleOptions options)
    {
        _http = http;
        _options = options;
    }

    public string Provider => _options.Provider;

    public string Model => _options.Model;

    public async IAsyncEnumerable<ModelStreamEvent> StreamAsync(ModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var names = new ToolNameMap(request.Tools);
        string body = BuildRequestBody(request).ToJsonString();

        using HttpResponseMessage response = await SendWithRetryAsync(body, cancellationToken).ConfigureAwait(false);
        using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        var accumulator = new StreamAccumulator();
        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal))
            {
                continue;
            }

            string data = line[5..].Trim();
            if (data == "[DONE]")
            {
                break;
            }

            string? text = accumulator.Apply(data);
            if (!string.IsNullOrEmpty(text))
            {
                yield return new ModelTextDelta(text);
            }
        }

        yield return accumulator.Complete(names, Provider, Model);
    }

    internal JsonObject BuildRequestBody(ModelRequest request)
    {
        var messages = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = request.SystemPrompt } };
        foreach (ChatMessage message in request.Messages)
        {
            messages.Add(ToWire(message));
        }

        var body = new JsonObject
        {
            ["model"] = _options.Model,
            ["messages"] = messages,
            ["stream"] = true,
            ["stream_options"] = new JsonObject { ["include_usage"] = true },
            ["max_tokens"] = _options.MaxTokens,
        };

        if (request.Tools.Count > 0)
        {
            var tools = new JsonArray();
            foreach (ToolDescriptor tool in request.Tools)
            {
                tools.Add(new JsonObject
                {
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = ToolNameMap.ToWire(tool.Name),
                        ["description"] = tool.Description,
                        ["parameters"] = ToolSchemas.Parameters(tool),
                    },
                });
            }

            body["tools"] = tools;
        }

        if (_options.ReasoningEffort is { } effort)
        {
            body["reasoning_effort"] = effort;
        }

        return body;
    }

    private JsonNode ToWire(ChatMessage message)
    {
        switch (message.Role)
        {
            case ChatRole.User:
                return new JsonObject { ["role"] = "user", ["content"] = Content(message) };

            case ChatRole.Tool:
                return new JsonObject { ["role"] = "tool", ["tool_call_id"] = message.ToolCallId, ["content"] = Content(message) };

            default:
                // Replay our own provider's message verbatim so fields like reasoning_content survive.
                if (message.Payload is { } payload && payload.Provider == Provider && JsonNode.Parse(payload.Json) is JsonObject native)
                {
                    return native;
                }

                var assistant = new JsonObject { ["role"] = "assistant", ["content"] = message.Text };
                if (message.ToolCalls.Count > 0)
                {
                    var calls = new JsonArray();
                    foreach (ToolCall call in message.ToolCalls)
                    {
                        calls.Add(WireToolCall(call.Id, ToolNameMap.ToWire(call.Name), call.ArgumentsJson));
                    }

                    assistant["tool_calls"] = calls;
                }

                return assistant;
        }
    }

    /// <summary>Plain text, or text plus image parts when the message carries images the model can see.</summary>
    private JsonNode Content(ChatMessage message)
    {
        if (message.Images.Count == 0)
        {
            return JsonValue.Create(message.Text);
        }

        if (!_options.SupportsImages)
        {
            return JsonValue.Create(message.Text + $"\n({message.Images.Count} image(s) omitted: the selected model cannot see images.)");
        }

        var parts = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = message.Text } };
        foreach (ImageAttachment image in message.Images)
        {
            parts.Add(new JsonObject
            {
                ["type"] = "image_url",
                ["image_url"] = new JsonObject { ["url"] = $"data:{image.MediaType};base64,{image.Base64Data}" },
            });
        }

        return parts;
    }

    private static JsonObject WireToolCall(string id, string wireName, string arguments) => new()
    {
        ["id"] = id,
        ["type"] = "function",
        ["function"] = new JsonObject { ["name"] = wireName, ["arguments"] = arguments },
    };

    private async Task<HttpResponseMessage> SendWithRetryAsync(string body, CancellationToken cancellationToken)
    {
        for (int attempt = 0; ; attempt++)
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, _options.BaseUrl.TrimEnd('/') + "/chat/completions")
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);
            message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

            HttpResponseMessage response;
            try
            {
                response = await _http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException ex) when (attempt < RetryDelaysMs.Length)
            {
                _ = ex;
                await Task.Delay(RetryDelaysMs[attempt], cancellationToken).ConfigureAwait(false);
                continue;
            }
            catch (HttpRequestException ex)
            {
                throw new ModelException($"Couldn't reach {Provider}. Check your internet connection.", retryable: true, ex);
            }

            if (response.IsSuccessStatusCode)
            {
                return response;
            }

            bool retryable = response.StatusCode is HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError;
            if (retryable && attempt < RetryDelaysMs.Length)
            {
                response.Dispose();
                await Task.Delay(RetryDelaysMs[attempt], cancellationToken).ConfigureAwait(false);
                continue;
            }

            string detail = await ReadErrorAsync(response, cancellationToken).ConfigureAwait(false);
            response.Dispose();
            throw DescribeFailure(response.StatusCode, detail);
        }
    }

    private ModelException DescribeFailure(HttpStatusCode status, string detail) => status switch
    {
        HttpStatusCode.Unauthorized => new($"{Provider} rejected the API key. Update it in Settings.", false),
        HttpStatusCode.PaymentRequired => new($"The {Provider} account has run out of credit.", false),
        HttpStatusCode.TooManyRequests => new($"{Provider} is rate limiting requests. Try again in a moment.", true),
        >= HttpStatusCode.InternalServerError => new($"{Provider} is having problems ({(int)status}). Try again shortly.", true),
        _ => new($"{Provider} rejected the request ({(int)status}){(detail.Length > 0 ? ": " + detail : ".")}", false),
    };

    private static async Task<string> ReadErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            string text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using JsonDocument doc = JsonDocument.Parse(text);
            if (doc.RootElement.TryGetProperty("error", out JsonElement error)
                && error.ValueKind == JsonValueKind.Object
                && error.TryGetProperty("message", out JsonElement message))
            {
                string value = message.GetString() ?? string.Empty;
                return value.Length > 200 ? value[..200] : value;
            }
        }
        catch (Exception ex) when (ex is JsonException or HttpRequestException or IOException)
        {
        }

        return string.Empty;
    }

    /// <summary>Folds streamed chunks into the finished message.</summary>
    internal sealed class StreamAccumulator
    {
        private readonly StringBuilder _text = new();
        private readonly StringBuilder _reasoning = new();
        private readonly SortedDictionary<int, (string Id, string Name, StringBuilder Arguments)> _calls = [];
        private string? _finishReason;
        private ModelUsage? _usage;

        /// <summary>Applies one <c>data:</c> payload and returns any new user-visible text.</summary>
        public string? Apply(string data)
        {
            using JsonDocument doc = JsonDocument.Parse(data);
            JsonElement root = doc.RootElement;

            if (root.TryGetProperty("usage", out JsonElement usage) && usage.ValueKind == JsonValueKind.Object)
            {
                _usage = new ModelUsage(
                    usage.TryGetProperty("prompt_tokens", out JsonElement p) ? p.GetInt64() : 0,
                    usage.TryGetProperty("completion_tokens", out JsonElement c) ? c.GetInt64() : 0);
            }

            if (!root.TryGetProperty("choices", out JsonElement choices) || choices.GetArrayLength() == 0)
            {
                return null;
            }

            JsonElement choice = choices[0];
            if (choice.TryGetProperty("finish_reason", out JsonElement finish) && finish.ValueKind == JsonValueKind.String)
            {
                _finishReason = finish.GetString();
            }

            if (!choice.TryGetProperty("delta", out JsonElement delta) || delta.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (delta.TryGetProperty("reasoning_content", out JsonElement reasoning) && reasoning.ValueKind == JsonValueKind.String)
            {
                _reasoning.Append(reasoning.GetString());
            }

            if (delta.TryGetProperty("tool_calls", out JsonElement toolCalls) && toolCalls.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement call in toolCalls.EnumerateArray())
                {
                    int index = call.TryGetProperty("index", out JsonElement i) ? i.GetInt32() : 0;
                    if (!_calls.TryGetValue(index, out var entry))
                    {
                        entry = (string.Empty, string.Empty, new StringBuilder());
                    }

                    if (call.TryGetProperty("id", out JsonElement id) && id.ValueKind == JsonValueKind.String)
                    {
                        entry.Id = id.GetString()!;
                    }

                    if (call.TryGetProperty("function", out JsonElement function))
                    {
                        if (function.TryGetProperty("name", out JsonElement name) && name.ValueKind == JsonValueKind.String)
                        {
                            entry.Name += name.GetString();
                        }

                        if (function.TryGetProperty("arguments", out JsonElement args) && args.ValueKind == JsonValueKind.String)
                        {
                            entry.Arguments.Append(args.GetString());
                        }
                    }

                    _calls[index] = entry;
                }
            }

            if (delta.TryGetProperty("content", out JsonElement content) && content.ValueKind == JsonValueKind.String)
            {
                string piece = content.GetString() ?? string.Empty;
                _text.Append(piece);
                return piece;
            }

            return null;
        }

        public ModelCompleted Complete(ToolNameMap names, string provider, string model)
        {
            var toolCalls = new List<ToolCall>();
            var wireCalls = new JsonArray();
            foreach ((string id, string wireName, StringBuilder arguments) in _calls.Values)
            {
                string callId = id.Length > 0 ? id : "call_" + Guid.NewGuid().ToString("N")[..12];
                toolCalls.Add(new ToolCall(callId, names.ToCatalog(wireName), arguments.ToString()));
                wireCalls.Add(WireToolCall(callId, wireName, arguments.ToString()));
            }

            var native = new JsonObject { ["role"] = "assistant", ["content"] = _text.ToString() };
            if (_reasoning.Length > 0)
            {
                native["reasoning_content"] = _reasoning.ToString();
            }

            if (wireCalls.Count > 0)
            {
                native["tool_calls"] = wireCalls;
            }

            var message = new ChatMessage
            {
                Role = ChatRole.Assistant,
                Text = _text.ToString(),
                ToolCalls = toolCalls,
                Payload = new ProviderPayload(provider, model, native.ToJsonString()),
            };

            string stop = _finishReason switch
            {
                "stop" => StopReasons.EndTurn,
                "tool_calls" => StopReasons.ToolUse,
                "length" => StopReasons.MaxTokens,
                "content_filter" => StopReasons.Refusal,
                null when toolCalls.Count > 0 => StopReasons.ToolUse,
                null => StopReasons.EndTurn,
                _ => StopReasons.Other,
            };

            return new ModelCompleted(message, stop, _usage);
        }
    }
}
