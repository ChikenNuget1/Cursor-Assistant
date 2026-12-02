using System.IO;
using System.Text.Json;
using CursorAssistant.App.Diagnostics;
using CursorAssistant.Security.Secrets;

namespace CursorAssistant.App.Settings;

/// <summary>
/// Non-security preferences. Some of these (appearance, position, volume) may later be adjustable by
/// the assistant through a dedicated tool; privacy settings such as screen awareness will not be.
/// </summary>
internal sealed class UserPreferences
{
    public string? CompanionMonitor { get; set; }

    public int? CompanionOffsetX { get; set; }

    public int? CompanionOffsetY { get; set; }

    public bool CompanionVisible { get; set; } = true;

    public bool ShowAssistantCursor { get; set; } = true;

    /// <summary>Whether the assistant cursor wanders, twirls and dozes on its own while idle.</summary>
    public bool PlayfulCursor { get; set; } = true;

    public bool DimDuringFullscreen { get; set; } = true;

    public bool ScreenAwarenessEnabled { get; set; } = true;
}

/// <summary>
/// Saves preferences with a seal (see <see cref="SettingsSeal"/>). If the file was changed outside the
/// app, it is ignored and the assistant starts with screen awareness paused, so tampering can never
/// switch observation back on.
/// </summary>
internal sealed class PreferencesStore
{
    private const string Purpose = "preferences.v1";
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private readonly SealedFile _file;

    public PreferencesStore(string directory, SettingsSeal seal)
    {
        Directory.CreateDirectory(directory);
        _file = new SealedFile(Path.Combine(directory, "preferences.json"), Purpose, seal);
    }

    public bool TamperDetected { get; private set; }

    public UserPreferences Load()
    {
        try
        {
            SealedFileRead read = _file.Read();
            if (read.Status == SealedFileStatus.Tampered)
            {
                TamperDetected = true;
                AppLog.Warn("Preferences were changed outside the app and were ignored; screen awareness starts paused.");
                return new UserPreferences { ScreenAwarenessEnabled = false };
            }

            if (read.Content is not null)
            {
                UserPreferences preferences = JsonSerializer.Deserialize<UserPreferences>(read.Content, Options) ?? new UserPreferences();
                if (read.Status == SealedFileStatus.Legacy)
                {
                    Save(preferences);
                }

                return preferences;
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Preferences could not be read and were reset: {ex.Message}");
        }

        return new UserPreferences();
    }

    public void Save(UserPreferences preferences)
    {
        try
        {
            _file.Write(JsonSerializer.Serialize(preferences, Options));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Preferences could not be saved: {ex.Message}");
        }
    }
}
