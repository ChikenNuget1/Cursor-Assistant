using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CursorAssistant.App.Diagnostics;
using CursorAssistant.App.Platform;
using CursorAssistant.Core.Desktop;
using CursorAssistant.Research;
using CursorAssistant.Security.Urls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace CursorAssistant.App.Research;

/// <summary>
/// The research panel: the assistant's summary, its graded sources, and a preview of the selected
/// source. It never takes focus (<c>WS_EX_NOACTIVATE</c>, shown without activation), so a game or
/// editor on another monitor keeps the keyboard. Pages load in a private WebView2 with no saved
/// sign-ins, and with downloads, pop-up windows, permission prompts, external app links, developer
/// tools, and requests to local or private-network addresses all refused.
/// </summary>
public partial class ResearchPanelWindow : Window
{
    private readonly UrlGuard _urls;
    private readonly string _dataFolder;
    private readonly nint _hwnd;
    private WebView2? _web;
    private Task<bool>? _webReady;
    private string? _pageUrl;

    internal ResearchPanelWindow(UrlGuard urls, string dataFolder)
    {
        InitializeComponent();
        _urls = urls;
        _dataFolder = dataFolder;
        _hwnd = OverlayWindow.Prepare(this, clickThrough: false);
        Closed += (_, _) => _web?.Dispose();
    }

    /// <summary>Raised when a preview finishes loading (true) or fails (false). For tests.</summary>
    internal event Action<bool>? PreviewLoaded;

    internal nint Handle => _hwnd;

    /// <summary>The address shown in the preview, which "Open in my browser" opens.</summary>
    internal string? PageUrl => _pageUrl;

    internal void ShowResearch(ResearchView view)
    {
        TopicText.Text = view.Topic;
        SummaryText.Text = view.Summary;
        SourceList.ItemsSource = view.Sources.Select(s => new SourceRow(s)).ToList();
        SourceList.SelectedIndex = -1;
        SourceList.SelectedIndex = 0;
    }

    /// <summary>Moves and sizes the panel in physical pixels and shows it without activating it.</summary>
    internal void PlaceAndShow(ScreenRect bounds)
    {
        // Moving onto a monitor with another DPI makes WPF resize the window; placing it again fixes the size.
        Place(bounds);
        if (!IsVisible)
        {
            Show();
        }

        Place(bounds);
    }

    private void Place(ScreenRect b) =>
        NativeMethods.SetWindowPos(_hwnd, NativeMethods.HwndTopmost, b.X, b.Y, b.Width, b.Height, NativeMethods.SwpNoActivate);

    private async void OnSourceSelected(object sender, SelectionChangedEventArgs e)
    {
        if (SourceList.SelectedItem is not SourceRow row)
        {
            return;
        }

        _pageUrl = row.Url;
        OpenButton.IsEnabled = true;
        try
        {
            await PreviewAsync(row.Url);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException)
        {
            AppLog.Warn($"The research panel couldn't preview a page: {ex.GetType().Name}");
            ShowPlaceholder("This page can't be previewed here. Use Open in my browser instead.");
            PreviewLoaded?.Invoke(false);
        }
    }

    private async Task PreviewAsync(string url)
    {
        if (!IsSafeNavigation(url))
        {
            ShowPlaceholder("This address can't be previewed.");
            PreviewLoaded?.Invoke(false);
            return;
        }

        _webReady ??= InitializeWebAsync();
        if (!await _webReady || _web?.CoreWebView2 is not { } core)
        {
            PreviewLoaded?.Invoke(false);
            return;
        }

        core.Navigate(url);
    }

    private async Task<bool> InitializeWebAsync()
    {
        try
        {
            _ = CoreWebView2Environment.GetAvailableBrowserVersionString();
        }
        catch (WebView2RuntimeNotFoundException)
        {
            ShowPlaceholder("Page previews need the Microsoft Edge WebView2 Runtime. Use Open in my browser instead.");
            return false;
        }

        var web = new WebView2
        {
            CreationProperties = new CoreWebView2CreationProperties
            {
                UserDataFolder = _dataFolder,
                IsInPrivateModeEnabled = true,
            },
            DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 15, 17, 25),
        };
        PageHost.Child = web;
        _web = web;
        try
        {
            await web.EnsureCoreWebView2Async();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or WebView2RuntimeNotFoundException or UnauthorizedAccessException)
        {
            AppLog.Error("The research panel's page preview couldn't start", ex);
            ShowPlaceholder("Page previews couldn't start. Use Open in my browser instead.");
            return false;
        }

        Lockdown(web.CoreWebView2);
        return true;
    }

    private void Lockdown(CoreWebView2 core)
    {
        CoreWebView2Settings settings = core.Settings;
        settings.AreDevToolsEnabled = false;
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreDefaultScriptDialogsEnabled = false;
        settings.AreHostObjectsAllowed = false;
        settings.IsWebMessageEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.IsSwipeNavigationEnabled = false;

        core.NavigationStarting += (_, e) => e.Cancel = !IsSafeNavigation(e.Uri);
        core.FrameNavigationStarting += (_, e) => e.Cancel = !IsSafeSubresource(e.Uri);
        core.NewWindowRequested += (_, e) =>
        {
            // Links that want a new window open in the panel instead, under the same rules.
            e.Handled = true;
            if (IsSafeNavigation(e.Uri))
            {
                core.Navigate(e.Uri);
            }
        };
        core.DownloadStarting += (_, e) =>
        {
            e.Cancel = true;
            e.Handled = true;
        };
        core.PermissionRequested += (_, e) =>
        {
            e.State = CoreWebView2PermissionState.Deny;
            e.Handled = true;
        };
        core.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
        core.BasicAuthenticationRequested += (_, e) => e.Cancel = true;
        core.ClientCertificateRequested += (_, e) =>
        {
            e.Cancel = true;
            e.Handled = true;
        };

        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += (_, e) =>
        {
            if (!IsSafeSubresource(e.Request.Uri))
            {
                e.Response = core.Environment.CreateWebResourceResponse(null, 403, "Blocked", string.Empty);
            }
        };

        core.SourceChanged += (_, _) =>
        {
            if (IsSafeNavigation(core.Source))
            {
                _pageUrl = core.Source;
            }
        };
        core.NavigationCompleted += (_, e) => PreviewLoaded?.Invoke(e.IsSuccess);
    }

    private bool IsSafeNavigation(string? url) => PreviewRules.IsSafeNavigation(_urls, url);

    private bool IsSafeSubresource(string? url) => PreviewRules.IsSafeSubresource(_urls, url);

    private void ShowPlaceholder(string text)
    {
        PagePlaceholder.Text = text;
        if (_web is not null)
        {
            PageHost.Child = null;
            _web.Dispose();
            _web = null;
            _webReady = null;
        }

        PageHost.Child = PagePlaceholder;
    }

    private void OnOpenInBrowser(object sender, RoutedEventArgs e)
    {
        // The user's own click: the address is checked again and handed to their default browser.
        UrlCheck check = _urls.Check(_pageUrl);
        if (check.IsAllowed && check.NormalizedUrl is { } url)
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    /// <summary>One row of the source list.</summary>
    internal sealed class SourceRow(ResearchSource source)
    {
        private static readonly Dictionary<SourceGrade, Brush> GradeBrushes = new()
        {
            [SourceGrade.Official] = Frozen(0x7E, 0xE0, 0x9A),
            [SourceGrade.Reputable] = Frozen(0x8C, 0xB4, 0xFF),
            [SourceGrade.Community] = Frozen(0xC9, 0xA7, 0xFF),
            [SourceGrade.Unverified] = Frozen(0xA5, 0xAD, 0xCB),
        };

        public string NumberText { get; } = source.Number.ToString(CultureInfo.InvariantCulture);

        public string Title { get; } = source.Title;

        public string Url { get; } = source.Url;

        public string GradeText { get; } = source.Assessment.Grade.ToString();

        public Brush GradeBrush { get; } = GradeBrushes[source.Assessment.Grade];

        public string OutdatedText { get; } = "Possibly outdated";

        public Visibility OutdatedVisibility { get; } = source.Assessment.PossiblyOutdated ? Visibility.Visible : Visibility.Collapsed;

        public string Meta { get; } = source.Site
            + (source.Published is { } date ? " · " + date.ToString("d MMM yyyy", CultureInfo.InvariantCulture) : string.Empty)
            + " · " + source.Assessment.Reason;

        public string Snippet { get; } = source.Snippet;

        private static SolidColorBrush Frozen(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }
    }
}

/// <summary>What the page preview may load.</summary>
internal static class PreviewRules
{
    /// <summary>Top-level pages: http(s) addresses the URL policy allows (never local or private hosts).</summary>
    public static bool IsSafeNavigation(UrlGuard urls, string? url) =>
        url is not null && (url == "about:blank" || urls.Check(url).IsAllowed);

    /// <summary>
    /// Frames and resources: http(s) under the same rule, plus the inline kinds pages build themselves
    /// (data:, blob:, about:). Everything else, such as file: or app protocols, is refused.
    /// </summary>
    public static bool IsSafeSubresource(UrlGuard urls, string? url)
    {
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
        {
            return false;
        }

        return uri.Scheme switch
        {
            "http" or "https" => urls.Check(url).IsAllowed,
            "data" or "blob" or "about" => true,
            _ => false,
        };
    }
}
