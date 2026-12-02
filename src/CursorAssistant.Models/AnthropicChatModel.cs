using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta;
using Anthropic.Models.Beta.Messages;
using CursorAssistant.Core.Actions;
using CursorAssistant.Core.Conversation;

namespace CursorAssistant.Models;

/// <param name="Effort">Output effort: <c>low</c>, <c>medium</c>, <c>high</c>, <c>xhigh</c>, or <c>max</c>.</param>
public sealed record AnthropicOptions(string Model, string ApiKey, string Effort = "low", int MaxTokens = 64000);

/// <summary>
/// Claude through the official Anthropic SDK (beta Messages endpoint, streaming). Adaptive thinking is
/// used, signed thinking blocks are replayed unchanged through <see cref="ProviderPayload"/>, and
/// server-side refusal fallbacks are enabled.
/// </summary>
public sealed class AnthropicChatModel : IChatModel
{
    public const string ProviderName = "Anthropic";

    private readonly AnthropicClient _client;
    private readonly AnthropicOptions _options;

    public AnthropicChatModel(AnthropicOptions options, HttpClient? http = null)
    {
        _options = options;
        _client = http is null
            ? new AnthropicClient { ApiKey = options.ApiKey }
            : new AnthropicClient { ApiKey = options.ApiKey, HttpClient = http, MaxRetries = 0 };
    }

    public string Provider => ProviderName;

    public string Model => _options.Model;

    public async IAsyncEnumerable<ModelStreamEvent> StreamAsync(ModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var names = new ToolNameMap(request.Tools);
        MessageCreateParams parameters = BuildParams(request);
        var blocks = new SortedDictionary<long, BlockBuilder>();
        string? stopReason = null;
        long inputTokens = 0;
        long outputTokens = 0;

        IAsyncEnumerator<BetaRawMessageStreamEvent> events = _client.Beta.Messages
            .CreateStreaming(parameters, cancellationToken)
            .GetAsyncEnumerator(cancellationToken);
        try
        {
            while (await MoveNextAsync(events).ConfigureAwait(false))
            {
                BetaRawMessageStreamEvent streamEvent = events.Current;
                if (streamEvent.TryPickStart(out var start))
                {
                    inputTokens = start.Message.Usage.InputTokens;
                }
                else if (streamEvent.TryPickContentBlockStart(out var blockStart))
                {
                    blocks[blockStart.Index] = BlockBuilder.From(blockStart.ContentBlock);
                }
                else if (streamEvent.TryPickContentBlockDelta(out var blockDelta)
                         && blocks.TryGetValue(blockDelta.Index, out BlockBuilder? block))
                {
                    if (blockDelta.Delta.TryPickText(out var text))
                    {
                        block.Text.Append(text.Text);
                        yield return new ModelTextDelta(text.Text);
                    }
                    else if (blockDelta.Delta.TryPickInputJson(out var json))
                    {
                        block.Input.Append(json.PartialJson);
                    }
                    else if (blockDelta.Delta.TryPickThinking(out var thinking))
                    {
                        block.Text.Append(thinking.Thinking);
                    }
                    else if (blockDelta.Delta.TryPickSignature(out var signature))
                    {
                        block.Signature += signature.Signature;
                    }
                }
                else if (streamEvent.TryPickDelta(out var messageDelta))
                {
                    stopReason = messageDelta.Delta.StopReason?.Raw();
                    outputTokens = messageDelta.Usage.OutputTokens;
                }
            }
        }
        finally
        {
            await events.DisposeAsync().ConfigureAwait(false);
        }

        yield return Complete(blocks.Values, names, stopReason, new ModelUsage(inputTokens, outputTokens));
    }

    private async Task<bool> MoveNextAsync(IAsyncEnumerator<BetaRawMessageStreamEvent> events)
    {
        try
        {
            return await events.MoveNextAsync().ConfigureAwait(false);
        }
        catch (AnthropicUnauthorizedException ex)
        {
            throw new ModelException("Anthropic rejected the API key. Update it in Settings.", false, ex);
        }
        catch (AnthropicRateLimitException ex)
        {
            throw new ModelException("Anthropic is rate limiting requests. Try again in a moment.", true, ex);
        }
        catch (AnthropicOverloadedException ex)
        {
            throw new ModelException("Anthropic is overloaded right now. Try again shortly.", true, ex);
        }
        catch (Anthropic5xxException ex)
        {
            throw new ModelException("Anthropic is having problems. Try again shortly.", true, ex);
        }
        catch (AnthropicIOException ex)
        {
            throw new ModelException("Couldn't reach Anthropic. Check your internet connection.", true, ex);
        }
        catch (AnthropicApiException ex)
        {
            throw new ModelException($"Anthropic rejected the request: {ex.Message}", false, ex);
        }
    }

    private MessageCreateParams BuildParams(ModelRequest request)
    {
        var tools = new List<BetaToolUnion>();
        foreach (ToolDescriptor tool in request.Tools)
        {
            JsonObject schema = ToolSchemas.Parameters(tool);
            tools.Add(new BetaTool
            {
                Name = ToolNameMap.ToWire(tool.Name),
                Description = tool.Description,
                InputSchema = new()
                {
                    Properties = schema["properties"]!.AsObject()
                        .ToDictionary(p => p.Key, p => JsonSerializer.SerializeToElement(p.Value)),
                    Required = [.. schema["required"]!.AsArray().Select(n => n!.GetValue<string>())],
                },
                // Tool inputs stream as generated; the permission controller validates every argument.
                EagerInputStreaming = true,
            });
        }

        return new MessageCreateParams
        {
            Model = _options.Model,
            MaxTokens = _options.MaxTokens,
            System = request.SystemPrompt,
            Messages = BuildMessages(request.Messages),
            Tools = tools,
            Thinking = new BetaThinkingConfigAdaptive(),
            OutputConfig = new BetaOutputConfig { Effort = ParseEffort(_options.Effort) },
            CacheControl = new BetaCacheControlEphemeral(),
            Betas = [AnthropicBeta.ServerSideFallback2026_07_01],
            Fallbacks = new Default(),
        };
    }

    private static Effort ParseEffort(string effort) => effort.ToLowerInvariant() switch
    {
        "medium" => Effort.Medium,
        "high" => Effort.High,
        "xhigh" => Effort.Xhigh,
        "max" => Effort.Max,
        _ => Effort.Low,
    };

    /// <summary>
    /// Converts the neutral history. Tool results become user messages, and consecutive user content
    /// is merged into one message as the API expects.
    /// </summary>
    private List<BetaMessageParam> BuildMessages(IReadOnlyList<ChatMessage> history)
    {
        var result = new List<BetaMessageParam>();
        List<BetaContentBlockParam>? pendingUser = null;

        void FlushUser()
        {
            if (pendingUser is { Count: > 0 })
            {
                result.Add(new BetaUserMessageParam { Content = pendingUser });
            }

            pendingUser = null;
        }

        foreach (ChatMessage message in history)
        {
            switch (message.Role)
            {
                case ChatRole.User:
                    pendingUser ??= [];
                    foreach (ImageAttachment image in message.Images)
                    {
                        pendingUser.Add(Image(image));
                    }

                    pendingUser.Add(new BetaTextBlockParam { Text = message.Text.Length > 0 ? message.Text : "(empty)" });
                    break;

                case ChatRole.Tool:
                    pendingUser ??= [];
                    pendingUser.Add(new BetaToolResultBlockParam
                    {
                        ToolUseID = message.ToolCallId ?? string.Empty,
                        Content = message.Images.Count == 0 ? message.Text : ToolResultBlocks(message),
                        IsError = message.IsError,
                    });
                    break;

                default:
                    FlushUser();
                    List<BetaContentBlockParam> content = AssistantContent(message);
                    if (content.Count > 0)
                    {
                        result.Add(new BetaAssistantMessageParam { Content = content });
                    }

                    break;
            }
        }

        FlushUser();
        return result;
    }

    private static List<Block> ToolResultBlocks(ChatMessage message)
    {
        var blocks = new List<Block> { new BetaTextBlockParam { Text = message.Text.Length > 0 ? message.Text : "(no text)" } };
        foreach (ImageAttachment image in message.Images)
        {
            blocks.Add(Image(image));
        }

        return blocks;
    }

    private static BetaImageBlockParam Image(ImageAttachment image) => new()
    {
        Source = new BetaBase64ImageSource
        {
            Data = image.Base64Data,
            MediaType = image.MediaType switch
            {
                "image/png" => MediaType.ImagePng,
                "image/gif" => MediaType.ImageGif,
                "image/webp" => MediaType.ImageWebP,
                _ => MediaType.ImageJpeg,
            },
        },
    };

    private List<BetaContentBlockParam> AssistantContent(ChatMessage message)
    {
        var content = new List<BetaContentBlockParam>();
        if (message.Payload is { } payload && payload.Provider == ProviderName && payload.Model == _options.Model)
        {
            foreach (StoredBlock block in JsonSerializer.Deserialize<List<StoredBlock>>(payload.Json) ?? [])
            {
                switch (block.Type)
                {
                    case "thinking":
                        content.Add(new BetaThinkingBlockParam { Thinking = block.Text ?? string.Empty, Signature = block.Signature ?? string.Empty });
                        break;
                    case "redacted_thinking":
                        content.Add(new BetaRedactedThinkingBlockParam { Data = block.Data ?? string.Empty });
                        break;
                    case "text" when !string.IsNullOrEmpty(block.Text):
                        content.Add(new BetaTextBlockParam { Text = block.Text });
                        break;
                    case "tool_use":
                        content.Add(ToolUse(block.Id!, block.Name!, block.Input));
                        break;
                }
            }

            return content;
        }

        if (message.Text.Length > 0)
        {
            content.Add(new BetaTextBlockParam { Text = message.Text });
        }

        foreach (ToolCall call in message.ToolCalls)
        {
            content.Add(ToolUse(call.Id, ToolNameMap.ToWire(call.Name), call.ArgumentsJson));
        }

        return content;
    }

    private static BetaToolUseBlockParam ToolUse(string id, string wireName, string? inputJson)
    {
        Dictionary<string, JsonElement> input = [];
        if (!string.IsNullOrWhiteSpace(inputJson))
        {
            try
            {
                input = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(inputJson) ?? [];
            }
            catch (JsonException)
            {
                // Keep the history valid; the agent already reported the malformed call as an error.
            }
        }

        return new BetaToolUseBlockParam { ID = id, Name = wireName, Input = input };
    }

    private ModelCompleted Complete(IEnumerable<BlockBuilder> blocks, ToolNameMap names, string? stopReason, ModelUsage usage)
    {
        var text = new StringBuilder();
        var calls = new List<ToolCall>();
        var stored = new List<StoredBlock>();

        foreach (BlockBuilder block in blocks)
        {
            switch (block.Type)
            {
                case "text":
                    text.Append(block.Text);
                    stored.Add(new StoredBlock("text", Text: block.Text.ToString()));
                    break;
                case "thinking":
                    stored.Add(new StoredBlock("thinking", Text: block.Text.ToString(), Signature: block.Signature));
                    break;
                case "redacted_thinking":
                    stored.Add(new StoredBlock("redacted_thinking", Data: block.Data));
                    break;
                case "tool_use":
                    string input = block.Input.Length > 0 ? block.Input.ToString() : "{}";
                    calls.Add(new ToolCall(block.Id!, names.ToCatalog(block.Name!), input));
                    stored.Add(new StoredBlock("tool_use", Id: block.Id, Name: block.Name, Input: input));
                    break;
            }
        }

        var message = new ChatMessage
        {
            Role = ChatRole.Assistant,
            Text = text.ToString(),
            ToolCalls = calls,
            Payload = new ProviderPayload(ProviderName, _options.Model, JsonSerializer.Serialize(stored)),
        };

        string stop = stopReason switch
        {
            "end_turn" or "stop_sequence" => StopReasons.EndTurn,
            "tool_use" => StopReasons.ToolUse,
            "max_tokens" => StopReasons.MaxTokens,
            "refusal" => StopReasons.Refusal,
            _ => StopReasons.Other,
        };

        return new ModelCompleted(message, stop, usage);
    }

    private sealed record StoredBlock(
        string Type,
        string? Text = null,
        string? Signature = null,
        string? Data = null,
        string? Id = null,
        string? Name = null,
        string? Input = null);

    private sealed class BlockBuilder
    {
        public string Type { get; private init; } = "other";

        public StringBuilder Text { get; } = new();

        public StringBuilder Input { get; } = new();

        public string Signature { get; set; } = string.Empty;

        public string? Data { get; private init; }

        public string? Id { get; private init; }

        public string? Name { get; private init; }

        public static BlockBuilder From(ContentBlock block)
        {
            if (block.TryPickBetaText(out var text))
            {
                var builder = new BlockBuilder { Type = "text" };
                builder.Text.Append(text.Text);
                return builder;
            }

            if (block.TryPickBetaThinking(out var thinking))
            {
                var builder = new BlockBuilder { Type = "thinking", Signature = thinking.Signature ?? string.Empty };
                builder.Text.Append(thinking.Thinking);
                return builder;
            }

            if (block.TryPickBetaRedactedThinking(out var redacted))
            {
                return new BlockBuilder { Type = "redacted_thinking", Data = redacted.Data };
            }

            if (block.TryPickBetaToolUse(out var toolUse))
            {
                return new BlockBuilder { Type = "tool_use", Id = toolUse.ID, Name = toolUse.Name };
            }

            return new BlockBuilder();
        }
    }
}
