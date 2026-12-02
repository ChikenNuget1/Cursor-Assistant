using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using CursorAssistant.App.Platform;
using CursorAssistant.Broker;
using CursorAssistant.Core.Desktop;
using CursorAssistant.Security.Secrets;
using CursorAssistant.Voice;

namespace CursorAssistant.App.Settings;

/// <summary>Services the settings window needs from the host. Implemented by the broker only.</summary>
internal interface ISettingsHost
{
    AssistantSettings CurrentSettings { get; }

    ISecretStore Secrets { get; }

    string SpeechModelStatus { get; }

    bool SpeechModelInstalled { get; }

    void ApplySettings(AssistantSettings settings);

    void OnApiKeyChanged();

    void TestVoice(string voiceName, int rate);

    Task DownloadSpeechModelAsync(IProgress<double> progress, CancellationToken cancellationToken);
}

/// <summary>
/// Trusted settings. Every change is applied as soon as it is made. API keys are written straight to
/// Credential Manager and never read back into the window.
/// </summary>
public partial class SettingsWindow : Window
{
    private readonly ISettingsHost _host;
    private readonly CancellationTokenSource _closing = new();
    private bool _loading = true;

    internal SettingsWindow(ISettingsHost host)
    {
        InitializeComponent();
        _host = host;
        Load(host.CurrentSettings);
        Closed += (_, _) => _closing.Cancel();
    }

    private void Load(AssistantSettings settings)
    {
        _loading = true;
        DeepSeekRadio.IsChecked = settings.Provider == AiProvider.DeepSeek;
        AnthropicRadio.IsChecked = settings.Provider == AiProvider.Anthropic;
        DeepSeekModelBox.Text = settings.DeepSeekModel;
        AnthropicModelBox.Text = settings.AnthropicModel;
        Select(DeepSeekReasoningBox, settings.DeepSeekReasoning);
        Select(AnthropicEffortBox, settings.AnthropicEffort);

        PushToTalkBox.ItemsSource = PushToTalkKey.Choices;
        PushToTalkBox.DisplayMemberPath = nameof(PushToTalkKey.Label);
        PushToTalkBox.SelectedItem = PushToTalkKey.FromName(settings.PushToTalkKey);
        SpokenRepliesBox.IsChecked = settings.SpokenReplies;

        var voices = new List<string> { "System default" };
        voices.AddRange(SpeechOutput.InstalledVoices());
        VoiceBox.ItemsSource = voices;
        VoiceBox.SelectedItem = voices.Contains(settings.VoiceName) ? settings.VoiceName : voices[0];
        RateSlider.Value = Math.Clamp(settings.SpeechRate, -5, 5);
        Select(LanguageBox, settings.SpeechLanguage);
        LoadMonitors(settings.ResearchMonitor);

        RefreshKeyStatus();
        RefreshModelStatus();
        _loading = false;
    }

    private AssistantSettings Read()
    {
        AssistantSettings settings = _host.CurrentSettings.Clone();
        settings.Provider = AnthropicRadio.IsChecked == true ? AiProvider.Anthropic : AiProvider.DeepSeek;
        settings.DeepSeekModel = NonEmpty(DeepSeekModelBox.Text, "deepseek-flash");
        settings.AnthropicModel = NonEmpty(AnthropicModelBox.Text, "claude-opus-5-5");
        settings.DeepSeekReasoning = SelectedTag(DeepSeekReasoningBox, "none");
        settings.AnthropicEffort = SelectedTag(AnthropicEffortBox, "low");
        settings.PushToTalkKey = (PushToTalkBox.SelectedItem as PushToTalkKey)?.Name ?? settings.PushToTalkKey;
        settings.SpokenReplies = SpokenRepliesBox.IsChecked == true;
        settings.VoiceName = VoiceBox.SelectedIndex > 0 ? (string)VoiceBox.SelectedItem : string.Empty;
        settings.SpeechRate = (int)RateSlider.Value;
        settings.SpeechLanguage = SelectedTag(LanguageBox, "auto");
        settings.ResearchMonitor = SelectedTag(ResearchMonitorBox, string.Empty);
        return settings;
    }

    private void Apply()
    {
        if (_loading)
        {
            return;
        }

        _host.ApplySettings(Read());
        StatusText.Text = "Saved.";
    }

    private void OnProviderChanged(object sender, RoutedEventArgs e) => Apply();

    private void OnFieldChanged(object sender, RoutedEventArgs e) => Apply();

    private void OnRateChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => Apply();

    private void OnSaveDeepSeekKey(object sender, RoutedEventArgs e) => SaveKey(DeepSeekKeyBox, SecretNames.DeepSeekApiKey);

    private void OnSaveAnthropicKey(object sender, RoutedEventArgs e) => SaveKey(AnthropicKeyBox, SecretNames.AnthropicApiKey);

    private void OnSaveTavilyKey(object sender, RoutedEventArgs e) => SaveKey(TavilyKeyBox, SecretNames.TavilyApiKey);

    private void OnRemoveTavilyKey(object sender, RoutedEventArgs e) => RemoveKey(SecretNames.TavilyApiKey);

    private void OnRemoveDeepSeekKey(object sender, RoutedEventArgs e) => RemoveKey(SecretNames.DeepSeekApiKey);

    private void OnRemoveAnthropicKey(object sender, RoutedEventArgs e) => RemoveKey(SecretNames.AnthropicApiKey);

    private void SaveKey(PasswordBox box, string name)
    {
        string key = box.Password.Trim();
        box.Clear();
        if (key.Length < 8)
        {
            StatusText.Text = "That doesn't look like an API key.";
            return;
        }

        try
        {
            _host.Secrets.Write(name, key);
        }
        catch (InvalidOperationException ex)
        {
            StatusText.Text = $"Couldn't save the key: {ex.Message}";
            return;
        }

        _host.OnApiKeyChanged();
        RefreshKeyStatus();
        StatusText.Text = _host.Secrets is FallbackSecretStore { LastWriteUsedFallback: true }
            ? "Key saved, encrypted for your Windows account. Windows Credential Manager is full on this PC, so it's kept in the app's protected data folder instead."
            : "Key saved to Windows Credential Manager.";
    }

    private void RemoveKey(string name)
    {
        try
        {
            _host.Secrets.Delete(name);
        }
        catch (InvalidOperationException ex)
        {
            StatusText.Text = $"Couldn't remove the key: {ex.Message}";
            return;
        }

        _host.OnApiKeyChanged();
        RefreshKeyStatus();
        StatusText.Text = "Key removed.";
    }

    private void RefreshKeyStatus()
    {
        DeepSeekKeyStatus.Text = _host.Secrets.Exists(SecretNames.DeepSeekApiKey) ? "A key is saved." : "No key saved.";
        AnthropicKeyStatus.Text = _host.Secrets.Exists(SecretNames.AnthropicApiKey) ? "A key is saved." : "No key saved.";
        TavilyKeyStatus.Text = _host.Secrets.Exists(SecretNames.TavilyApiKey) ? "A key is saved." : "No key saved; web research is off until you add one.";
    }

    /// <summary>Automatic, every connected monitor, and the saved choice even if it is unplugged right now.</summary>
    private void LoadMonitors(string saved)
    {
        ResearchMonitorBox.Items.Clear();
        ResearchMonitorBox.Items.Add(new ComboBoxItem { Tag = string.Empty, Content = "Another monitor than the one I'm using (automatic)" });
        foreach (MonitorDescriptor monitor in DisplayService.GetMonitors())
        {
            ResearchMonitorBox.Items.Add(new ComboBoxItem
            {
                Tag = monitor.DeviceName,
                Content = $"{char.ToUpperInvariant(DisplayService.FriendlyName(monitor)[0])}{DisplayService.FriendlyName(monitor)[1..]} ({monitor.Bounds.Width} x {monitor.Bounds.Height})",
            });
        }

        if (saved.Length > 0 && !ResearchMonitorBox.Items.OfType<ComboBoxItem>().Any(i => string.Equals(i.Tag as string, saved, StringComparison.OrdinalIgnoreCase)))
        {
            ResearchMonitorBox.Items.Add(new ComboBoxItem { Tag = saved, Content = $"{MonitorNames.Friendly(saved)} (not connected)" });
        }

        Select(ResearchMonitorBox, saved);
    }

    private void RefreshModelStatus()
    {
        ModelStatus.Text = _host.SpeechModelStatus;
        DownloadButton.Visibility = _host.SpeechModelInstalled ? Visibility.Collapsed : Visibility.Visible;
        DownloadButton.Content = $"Download ({SpeechModels.Small.SizeDescription})";
    }

    private void OnTestVoice(object sender, RoutedEventArgs e)
    {
        AssistantSettings settings = Read();
        _host.TestVoice(settings.VoiceName, settings.SpeechRate);
    }

    private async void OnDownloadModel(object sender, RoutedEventArgs e)
    {
        DownloadButton.IsEnabled = false;
        DownloadProgress.Visibility = Visibility.Visible;
        StatusText.Text = $"Downloading the speech model from {SpeechModels.Small.Source.Host}...";
        try
        {
            await _host.DownloadSpeechModelAsync(new Progress<double>(p => DownloadProgress.Value = p), _closing.Token);
            StatusText.Text = "Speech model installed and verified.";
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Download cancelled.";
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            StatusText.Text = $"Download failed: {ex.Message}";
        }
        finally
        {
            DownloadButton.IsEnabled = true;
            DownloadProgress.Visibility = Visibility.Collapsed;
            if (!_closing.IsCancellationRequested)
            {
                RefreshModelStatus();
            }
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private static void Select(ComboBox box, string tag)
    {
        foreach (ComboBoxItem item in box.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
            {
                box.SelectedItem = item;
                return;
            }
        }

        box.SelectedIndex = 0;
    }

    private static string SelectedTag(ComboBox box, string fallback) =>
        (box.SelectedItem as ComboBoxItem)?.Tag as string ?? fallback;

    private static string NonEmpty(string value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
}
