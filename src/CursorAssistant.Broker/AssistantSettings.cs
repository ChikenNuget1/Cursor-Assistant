using System.Text.Json;
using System.Text.Json.Serialization;
using CursorAssistant.Security.Secrets;

namespace CursorAssistant.Broker;

public enum AiProvider
{
    DeepSeek,
    Anthropic,
}

/// <summary>
/// Model, provider, and voice settings. They are changed only through the trusted settings window;
/// the agent has no tool or message that reads or writes them. API keys are not stored here.
/// </summary>
public sealed class AssistantSettings
{
    public AiProvider Provider { get; set; } = AiProvider.DeepSeek;

    public string DeepSeekBaseUrl { get; set; } = "https://api.deepseek.com";

    public string DeepSeekModel { get; set; } = "deepseek-flash";

    /// <summary>DeepSeek <c>reasoning_effort</c>: <c>none</c> (fastest replies), <c>low</c>, or <c>high</c>.</summary>
    public string DeepSeekReasoning { get; set; } = "none";

    public string AnthropicModel { get; set; } = "claude-opus-5-5";

    /// <summary>Claude effort: <c>low</c> keeps spoken replies quick; raise for harder tasks.</summary>
    public string AnthropicEffort { get; set; } = "low";

    /// <summary>Push-to-talk key name, e.g. <c>RightCtrl</c>, <c>RightAlt</c>, <c>F13</c>, <c>Pause</c>.</summary>
    public string PushToTalkKey { get; set; } = "RightCtrl";

    public bool SpokenReplies { get; set; } = true;

    /// <summary>Installed Windows voice name; empty for the system default.</summary>
    public string VoiceName { get; set; } = string.Empty;

    /// <summary>-10 (slow) to 10 (fast).</summary>
    public int SpeechRate { get; set; } = 1;

    /// <summary>Whisper language code, or <c>auto</c>.</summary>
    public string SpeechLanguage { get; set; } = "auto";

    /// <summary>Monitor (device name) for the research panel; empty means another monitor than the one the user is working on.</summary>
    public string ResearchMonitor { get; set; } = string.Empty;

    public AssistantSettings Clone() => (AssistantSettings)MemberwiseClone();

    /// <summary>Changing these invalidates the conversation, because provider-native history cannot be carried across.</summary>
    public string ProviderFingerprint() => Provider == AiProvider.DeepSeek
        ? $"{Provider}|{DeepSeekBaseUrl}|{DeepSeekModel}|{DeepSeekReasoning}"
        : $"{Provider}|{AnthropicModel}";
}

/// <summary>
/// Saves settings as JSON with a seal (see <see cref="SettingsSeal"/>). A file changed outside the
/// settings window is ignored in favour of the defaults, which send nothing anywhere unexpected.
/// </summary>
public sealed class AssistantSettingsStore
{
    private const string Purpose = "assistant-settings.v1";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly SealedFile _file;

    public AssistantSettingsStore(string directory, SettingsSeal seal)
    {
        Directory.CreateDirectory(directory);
        _file = new SealedFile(Path.Combine(directory, "assistant-settings.json"), Purpose, seal);
    }

    /// <summary>How the last <see cref="Load"/> went; <see cref="SealedFileStatus.Tampered"/> means the file was ignored.</summary>
    public SealedFileStatus LastLoadStatus { get; private set; } = SealedFileStatus.Missing;

    public AssistantSettings Load()
    {
        try
        {
            SealedFileRead read = _file.Read();
            LastLoadStatus = read.Status;
            if (read.IsTrusted && read.Content is not null)
            {
                AssistantSettings settings = JsonSerializer.Deserialize<AssistantSettings>(read.Content, Options) ?? new AssistantSettings();
                if (read.Status == SealedFileStatus.Legacy)
                {
                    TrySave(settings);
                }

                return settings;
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
        }

        return new AssistantSettings();
    }

    public void Save(AssistantSettings settings) => _file.Write(JsonSerializer.Serialize(settings, Options));

    private void TrySave(AssistantSettings settings)
    {
        try
        {
            Save(settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
