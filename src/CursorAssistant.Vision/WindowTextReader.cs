using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using CursorAssistant.Core.Desktop;

namespace CursorAssistant.Vision;

public sealed record WindowTextOptions(
    int MaxElements = 600,
    int MaxCharacters = 8000,
    int MaxDepth = 30,
    int MaxVisibleTextCharacters = 4000,
    bool IncludeOffscreen = false)
{
    public TimeSpan Budget { get; init; } = TimeSpan.FromSeconds(2.5);
}

/// <summary>What an element can do through accessibility.</summary>
[Flags]
public enum UiCapabilities
{
    None = 0,
    Invoke = 1,
    Toggle = 2,
    Select = 4,
    ExpandCollapse = 8,
    EditValue = 16,
    Scroll = 32,
    Text = 64,
}

/// <summary>An element the assistant may act on, numbered in the reading it came from.</summary>
public sealed record UiElementRef(
    int Id,
    AutomationElement Element,
    string Kind,
    string Name,
    UiCapabilities Capabilities,
    ScreenRect Bounds,
    bool IsPassword,
    bool IsEnabled)
{
    public string Describe() => Name.Length > 0 ? $"'{Name}' ({Kind})" : $"an unlabelled {Kind}";
}

/// <summary>One piece of text found in the window. <see cref="Id"/> is set when the element can be acted on.</summary>
public sealed record WindowTextLine(string Kind, string Text, bool Focused, int? Id = null);

public sealed record WindowReading(
    string Title,
    IReadOnlyList<WindowTextLine> Lines,
    string? VisibleText,
    bool Truncated,
    string? Problem)
{
    public bool HasContent => Lines.Count > 0 || !string.IsNullOrWhiteSpace(VisibleText);

    /// <summary>Actionable elements by number. Valid only for the window and moment they were read.</summary>
    public IReadOnlyDictionary<int, UiElementRef> Elements { get; init; } = new Dictionary<int, UiElementRef>();
}

/// <summary>
/// Reads a window through UI Automation: control names and values, the visible text of the focused
/// document (terminals, editors, web pages), and numbered references to the elements that can be
/// acted on. Password fields are never read. Bounded by element count, text size, depth, and time so
/// slow or huge trees cannot stall the assistant. Call it off the UI thread.
/// </summary>
public static class WindowTextReader
{
    private static readonly HashSet<string> NoiseKinds = new(StringComparer.Ordinal)
    {
        "scroll bar", "thumb", "title bar", "separator", "tool tip",
    };

    public static WindowReading Read(nint hwnd, WindowTextOptions? options = null)
    {
        options ??= new WindowTextOptions();
        var clock = Stopwatch.StartNew();
        var cache = new CacheRequest();
        cache.Add(AutomationElement.NameProperty);
        cache.Add(AutomationElement.ControlTypeProperty);
        cache.Add(AutomationElement.IsOffscreenProperty);
        cache.Add(AutomationElement.IsPasswordProperty);
        cache.Add(AutomationElement.IsEnabledProperty);
        cache.Add(AutomationElement.HasKeyboardFocusProperty);
        cache.Add(AutomationElement.BoundingRectangleProperty);
        cache.Add(AutomationElement.IsValuePatternAvailableProperty);
        cache.Add(AutomationElement.IsTextPatternAvailableProperty);
        cache.Add(AutomationElement.IsInvokePatternAvailableProperty);
        cache.Add(AutomationElement.IsTogglePatternAvailableProperty);
        cache.Add(AutomationElement.IsSelectionItemPatternAvailableProperty);
        cache.Add(AutomationElement.IsExpandCollapsePatternAvailableProperty);
        cache.Add(AutomationElement.IsScrollPatternAvailableProperty);
        cache.Add(ValuePattern.Pattern);
        cache.Add(ValuePattern.ValueProperty);
        cache.Add(ValuePattern.IsReadOnlyProperty);

        AutomationElement root;
        try
        {
            using (cache.Activate())
            {
                root = AutomationElement.FromHandle(hwnd);
            }
        }
        catch (Exception ex) when (IsUiaFailure(ex))
        {
            return new WindowReading(string.Empty, [], null, false, "This window can't be read through accessibility.");
        }

        var state = new WalkState(options, clock, cache);
        string title = Clean(SafeCached(root, AutomationElement.NameProperty) as string, 300);
        Walk(root, 0, state);

        bool hasContent = state.Lines.Count > 0 || state.VisibleText.Length > 0;
        string? problem = hasContent
            ? null
            : "The window exposed no readable text. It may be a game or custom-drawn app, or be running as administrator.";

        return new WindowReading(
            title,
            state.Lines,
            state.VisibleText.Length > 0 ? state.VisibleText.ToString() : null,
            state.Truncated,
            problem)
        {
            Elements = state.Elements,
        };
    }

    /// <summary>A compact, model-friendly rendering of a reading. Actionable elements show their number.</summary>
    public static string Format(WindowReading reading, int maxCharacters = 9000)
    {
        var text = new StringBuilder();
        text.Append("Window: ").AppendLine(reading.Title.Length > 0 ? reading.Title : "(untitled)");

        WindowTextLine? focused = reading.Lines.FirstOrDefault(l => l.Focused);
        if (focused is not null)
        {
            text.Append("Focused: ").Append(Label(focused)).Append(' ').AppendLine(focused.Text);
        }

        if (!string.IsNullOrWhiteSpace(reading.VisibleText))
        {
            text.AppendLine("Visible text in the focused document:");
            text.AppendLine("<<<");
            text.AppendLine(reading.VisibleText.Trim());
            text.AppendLine(">>>");
        }

        if (reading.Lines.Count > 0)
        {
            text.AppendLine(reading.Elements.Count > 0
                ? "Controls and text, in reading order (#numbers can be used with the ui tools):"
                : "Controls and text, in reading order:");
            foreach (WindowTextLine line in reading.Lines)
            {
                if (text.Length >= maxCharacters)
                {
                    break;
                }

                text.Append("- ").Append(Label(line)).Append(' ').AppendLine(line.Text);
            }
        }

        if (reading.Truncated || text.Length >= maxCharacters)
        {
            text.AppendLine("(The window had more content than was read.)");
        }

        string result = text.ToString();
        return result.Length <= maxCharacters ? result : result[..maxCharacters];
    }

    private static string Label(WindowTextLine line) => line.Id is int id ? $"[{line.Kind} #{id}]" : $"[{line.Kind}]";

    private static void Walk(AutomationElement element, int depth, WalkState state)
    {
        if (state.ShouldStop())
        {
            return;
        }

        Visit(element, depth, state);

        if (depth >= state.Options.MaxDepth)
        {
            return;
        }

        AutomationElement? child;
        try
        {
            child = TreeWalker.ControlViewWalker.GetFirstChild(element, state.Cache);
        }
        catch (Exception ex) when (IsUiaFailure(ex))
        {
            return;
        }

        while (child is not null && !state.ShouldStop())
        {
            bool offscreen = SafeCached(child, AutomationElement.IsOffscreenProperty) is true;
            if (!offscreen || state.Options.IncludeOffscreen)
            {
                Walk(child, depth + 1, state);
            }

            try
            {
                child = TreeWalker.ControlViewWalker.GetNextSibling(child, state.Cache);
            }
            catch (Exception ex) when (IsUiaFailure(ex))
            {
                return;
            }
        }
    }

    private static void Visit(AutomationElement element, int depth, WalkState state)
    {
        state.Visited++;
        string kind = SafeCached(element, AutomationElement.ControlTypeProperty) is ControlType type
            ? type.LocalizedControlType ?? type.ProgrammaticName
            : "element";
        kind = kind.Replace("ControlType.", string.Empty, StringComparison.Ordinal).ToLowerInvariant();

        bool isPassword = SafeCached(element, AutomationElement.IsPasswordProperty) is true;
        bool focused = SafeCached(element, AutomationElement.HasKeyboardFocusProperty) is true;
        string name = Clean(SafeCached(element, AutomationElement.NameProperty) as string, 300);
        UiCapabilities capabilities = Capabilities(element, kind);

        string value = string.Empty;
        if (!isPassword && SafeCached(element, AutomationElement.IsValuePatternAvailableProperty) is true)
        {
            value = Clean(SafeCached(element, ValuePattern.ValueProperty) as string, 500);
        }

        if (!isPassword
            && state.TextReads < 2
            && (focused || kind == "document")
            && capabilities.HasFlag(UiCapabilities.Text))
        {
            ReadVisibleText(element, state);
        }

        if (depth == 0 || NoiseKinds.Contains(kind))
        {
            return;
        }

        string text = (name, value) switch
        {
            ({ Length: > 0 }, { Length: > 0 }) when !string.Equals(name, value, StringComparison.Ordinal) => $"{name}: {value}",
            ({ Length: > 0 }, _) => name,
            (_, { Length: > 0 }) => value,
            _ => string.Empty,
        };

        if (isPassword)
        {
            text = name.Length > 0 ? $"{name} (password field, not read)" : "(password field, not read)";
        }

        bool actionable = capabilities != UiCapabilities.None && capabilities != UiCapabilities.Text
            || capabilities.HasFlag(UiCapabilities.Text) && kind is "document" or "edit";
        if (actionable && SafeCached(element, AutomationElement.IsEnabledProperty) is not false)
        {
            int id = state.Elements.Count + 1;
            state.Elements[id] = new UiElementRef(id, element, kind, name, capabilities, Bounds(element), isPassword, true);
            text = text.Length > 0 ? text : "(unlabelled)";
            state.Lines.Add(new WindowTextLine(kind, text, focused, id));
            state.Characters += text.Length + kind.Length + 10;
            return;
        }

        if (text.Length == 0 || state.Lines.Count > 0 && state.Lines[^1].Text == text)
        {
            return;
        }

        state.Lines.Add(new WindowTextLine(kind, text, focused));
        state.Characters += text.Length + kind.Length + 6;
    }

    private static UiCapabilities Capabilities(AutomationElement element, string kind)
    {
        var capabilities = UiCapabilities.None;
        if (SafeCached(element, AutomationElement.IsInvokePatternAvailableProperty) is true)
        {
            capabilities |= UiCapabilities.Invoke;
        }

        if (SafeCached(element, AutomationElement.IsTogglePatternAvailableProperty) is true)
        {
            capabilities |= UiCapabilities.Toggle;
        }

        if (SafeCached(element, AutomationElement.IsSelectionItemPatternAvailableProperty) is true)
        {
            capabilities |= UiCapabilities.Select;
        }

        if (SafeCached(element, AutomationElement.IsExpandCollapsePatternAvailableProperty) is true)
        {
            capabilities |= UiCapabilities.ExpandCollapse;
        }

        if (SafeCached(element, AutomationElement.IsScrollPatternAvailableProperty) is true)
        {
            capabilities |= UiCapabilities.Scroll;
        }

        if (SafeCached(element, AutomationElement.IsValuePatternAvailableProperty) is true
            && SafeCached(element, ValuePattern.IsReadOnlyProperty) is false)
        {
            capabilities |= UiCapabilities.EditValue;
        }

        if (SafeCached(element, AutomationElement.IsTextPatternAvailableProperty) is true)
        {
            capabilities |= UiCapabilities.Text;
        }

        // Plain text labels often expose only a scroll or text pattern; they are not targets.
        if (kind == "text")
        {
            capabilities &= ~(UiCapabilities.Scroll | UiCapabilities.Text);
        }

        return capabilities;
    }

    private static ScreenRect Bounds(AutomationElement element)
    {
        if (SafeCached(element, AutomationElement.BoundingRectangleProperty) is System.Windows.Rect rect && !rect.IsEmpty)
        {
            return new ScreenRect((int)rect.X, (int)rect.Y, (int)rect.Width, (int)rect.Height);
        }

        return default;
    }

    private static void ReadVisibleText(AutomationElement element, WalkState state)
    {
        state.TextReads++;
        try
        {
            var pattern = (TextPattern)element.GetCurrentPattern(TextPattern.Pattern);
            var text = new StringBuilder();
            foreach (TextPatternRange range in pattern.GetVisibleRanges())
            {
                int remaining = state.Options.MaxVisibleTextCharacters - state.VisibleText.Length - text.Length;
                if (remaining <= 0)
                {
                    break;
                }

                text.Append(range.GetText(remaining));
            }

            string cleaned = text.ToString().Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
            if (cleaned.Length > 0)
            {
                if (state.VisibleText.Length > 0)
                {
                    state.VisibleText.Append("\n---\n");
                }

                state.VisibleText.Append(cleaned);
            }
        }
        catch (Exception ex) when (IsUiaFailure(ex))
        {
        }
    }

    private static object? SafeCached(AutomationElement element, AutomationProperty property)
    {
        try
        {
            object value = element.GetCachedPropertyValue(property, ignoreDefaultValue: true);
            return value == AutomationElement.NotSupported ? null : value;
        }
        catch (Exception ex) when (IsUiaFailure(ex))
        {
            return null;
        }
    }

    private static string Clean(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        string collapsed = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return collapsed.Length <= max ? collapsed : collapsed[..max] + "...";
    }

    internal static bool IsUiaFailure(Exception ex) =>
        ex is ElementNotAvailableException or InvalidOperationException or ArgumentException or COMException or TimeoutException or NotSupportedException;

    private sealed class WalkState(WindowTextOptions options, Stopwatch clock, CacheRequest cache)
    {
        public WindowTextOptions Options { get; } = options;

        public CacheRequest Cache { get; } = cache;

        public List<WindowTextLine> Lines { get; } = [];

        public Dictionary<int, UiElementRef> Elements { get; } = [];

        public StringBuilder VisibleText { get; } = new();

        public int Visited { get; set; }

        public int Characters { get; set; }

        public int TextReads { get; set; }

        public bool Truncated { get; private set; }

        public bool ShouldStop()
        {
            if (Visited >= Options.MaxElements || Characters >= Options.MaxCharacters || clock.Elapsed >= Options.Budget)
            {
                Truncated = true;
                return true;
            }

            return false;
        }
    }
}
