using System.IO;
using System.Text.Json;
using CursorAssistant.App.Diagnostics;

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

    public bool DimDuringFullscreen { get; set; } = true;

    public bool ScreenAwarenessEnabled { get; set; } = true;
}

internal sealed class PreferencesStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private readonly string _path;

    public PreferencesStore(string directory)
    {
        Directory.CreateDirectory(directory);
        _path = Path.Combine(directory, "preferences.json");
    }

    public UserPreferences Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                return JsonSerializer.Deserialize<UserPreferences>(File.ReadAllText(_path), Options) ?? new UserPreferences();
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
            string temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(preferences, Options));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Preferences could not be saved: {ex.Message}");
        }
    }
}
