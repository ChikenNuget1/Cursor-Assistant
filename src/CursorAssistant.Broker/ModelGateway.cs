using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using CursorAssistant.Core;
using CursorAssistant.Core.Actions;
using CursorAssistant.Core.Conversation;
using CursorAssistant.Models;
using CursorAssistant.Security.Secrets;

namespace CursorAssistant.Broker;

/// <summary>What the agent host needs from the model gateway (an interface so tests can substitute it).</summary>
public interface IModelGateway
{
    IAsyncEnumerable<ModelStreamEvent> StreamAsync(IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken);
}

/// <summary>
/// Runs completions for the agent. The system prompt, the tool list, the provider, the model, and
/// the API key all come from the broker's trusted side; the agent supplies only the conversation.
/// </summary>
public sealed class ModelGateway : IModelGateway
{
    private static readonly Lazy<string> BasePrompt = new(LoadPrompt);

    private readonly Func<AssistantSettings> _settings;
    private readonly ISecretStore _secrets;
    private readonly Func<IReadOnlyList<ToolDescriptor>> _tools;
    private readonly Func<OperatingMode> _mode;
    private readonly HttpClient _http;

    public ModelGateway(
        Func<AssistantSettings> settings,
        ISecretStore secrets,
        Func<IReadOnlyList<ToolDescriptor>> tools,
        Func<OperatingMode> mode,
        HttpClient http)
    {
        _settings = settings;
        _secrets = secrets;
        _tools = tools;
        _mode = mode;
        _http = http;
    }

    public static string ProviderDisplayName(AiProvider provider) => provider switch
    {
        AiProvider.Anthropic => "Anthropic Claude",
        _ => "DeepSeek",
    };

    public async IAsyncEnumerable<ModelStreamEvent> StreamAsync(
        IReadOnlyList<ChatMessage> messages,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        AssistantSettings settings = _settings();
        IChatModel model = CreateModel(settings);
        var request = new ModelRequest(BuildSystemPrompt(_mode(), DateTime.Now), messages, ToolsFor(settings, _tools()));
        await foreach (ModelStreamEvent streamEvent in model.StreamAsync(request, cancellationToken).ConfigureAwait(false))
        {
            yield return streamEvent;
        }
    }

    /// <summary>
    /// Whether the selected model accepts images. All current Claude models do; of DeepSeek's API
    /// models only the Flash line does (V4 Pro does not).
    /// </summary>
    public static bool SupportsImages(AssistantSettings settings) =>
        settings.Provider == AiProvider.Anthropic
        || settings.DeepSeekModel.Contains("flash", StringComparison.OrdinalIgnoreCase);

    /// <summary>Tools offered to the model: screenshots are left out when it could not see them.</summary>
    public static IReadOnlyList<ToolDescriptor> ToolsFor(AssistantSettings settings, IReadOnlyList<ToolDescriptor> available) =>
        SupportsImages(settings)
            ? available
            : [.. available.Where(t => t.Name != Security.Tools.ToolCatalog.CaptureScreen.Name)];

    /// <summary>The trusted prompt plus a short context block. Only the date (not the time) varies, to keep prompt caching effective.</summary>
    public static string BuildSystemPrompt(OperatingMode mode, DateTime now)
    {
        string modeHelp = mode switch
        {
            OperatingMode.Companion => "You may talk and show information. Actions on the computer need Co-pilot mode.",
            OperatingMode.CoPilot => "You may take single actions the user asks for; some need their approval.",
            _ => "You may carry out multi-step tasks. Most actions happen without the user's approval, so do only what they asked; destructive actions and apps that can run commands still need their approval.",
        };

        return $"""
            {BasePrompt.Value.Trim()}

            Current context
            - Operating mode: {mode.DisplayName()}. {modeHelp}
            - Today's date: {now.ToString("dddd d MMMM yyyy", CultureInfo.InvariantCulture)}.
            """;
    }

    private IChatModel CreateModel(AssistantSettings settings)
    {
        switch (settings.Provider)
        {
            case AiProvider.Anthropic:
                string anthropicKey = _secrets.Read(SecretNames.AnthropicApiKey)
                    ?? throw new ModelException("There's no Anthropic API key yet. Add one in Settings (right-click me).", false);
                return new AnthropicChatModel(new AnthropicOptions(settings.AnthropicModel, anthropicKey, settings.AnthropicEffort));

            default:
                string deepSeekKey = _secrets.Read(SecretNames.DeepSeekApiKey)
                    ?? throw new ModelException("There's no DeepSeek API key yet. Add one in Settings (right-click me).", false);
                return new OpenAiCompatibleChatModel(_http, new OpenAiCompatibleOptions(
                    "DeepSeek",
                    settings.DeepSeekBaseUrl,
                    settings.DeepSeekModel,
                    deepSeekKey,
                    MaxTokens: 8192,
                    ReasoningEffort: settings.DeepSeekReasoning,
                    SupportsImages: SupportsImages(settings)));
        }
    }

    private static string LoadPrompt()
    {
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("CursorAssistant.Broker.SystemPrompt.md")
            ?? throw new InvalidOperationException("The system prompt resource is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
