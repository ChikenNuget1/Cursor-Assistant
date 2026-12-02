using System.Windows.Automation;
using CursorAssistant.Core.Desktop;

namespace CursorAssistant.Vision;

public enum UiActionMethod
{
    Invoked,
    Toggled,
    Selected,
    Expanded,
    Collapsed,
    ValueSet,
    Scrolled,

    /// <summary>No accessible action exists; only a real pointer click would work.</summary>
    NeedsPointer,

    /// <summary>The element takes text only through the keyboard.</summary>
    NeedsKeyboard,

    Failed,
}

public sealed record UiActionResult(UiActionMethod Method, string Detail)
{
    public bool Done => Method is not (UiActionMethod.NeedsPointer or UiActionMethod.NeedsKeyboard or UiActionMethod.Failed);
}

/// <summary>
/// Acts on elements through UI Automation patterns, so the user's mouse and keyboard are untouched.
/// When no pattern fits, the result says what fallback would be needed instead of guessing.
/// Call off the UI thread; some applications block inside a pattern call until a dialog closes.
/// </summary>
public static class UiActions
{
    /// <summary>The element still exists, is enabled, and has the same name as when it was read.</summary>
    public static string? CheckStillValid(UiElementRef target)
    {
        try
        {
            AutomationElement.AutomationElementInformation current = target.Element.Current;
            if (!current.IsEnabled)
            {
                return $"{target.Describe()} is disabled right now.";
            }

            string name = string.Join(' ', (current.Name ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (target.Name.Length > 0 && !name.StartsWith(target.Name.TrimEnd('.'), StringComparison.Ordinal))
            {
                return $"The element changed since the window was read (it is now '{name}'). Read the window again.";
            }

            return null;
        }
        catch (Exception ex) when (WindowTextReader.IsUiaFailure(ex))
        {
            return "That element no longer exists. Read the window again.";
        }
    }

    public static UiActionResult Click(UiElementRef target)
    {
        try
        {
            AutomationElement element = target.Element;
            if (target.Capabilities.HasFlag(UiCapabilities.Invoke))
            {
                ((InvokePattern)element.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                return new UiActionResult(UiActionMethod.Invoked, $"Pressed {target.Describe()}.");
            }

            if (target.Capabilities.HasFlag(UiCapabilities.Toggle))
            {
                var toggle = (TogglePattern)element.GetCurrentPattern(TogglePattern.Pattern);
                toggle.Toggle();
                return new UiActionResult(UiActionMethod.Toggled, $"Toggled {target.Describe()}; it is now {toggle.Current.ToggleState.ToString().ToLowerInvariant()}.");
            }

            if (target.Capabilities.HasFlag(UiCapabilities.Select))
            {
                ((SelectionItemPattern)element.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
                return new UiActionResult(UiActionMethod.Selected, $"Selected {target.Describe()}.");
            }

            if (target.Capabilities.HasFlag(UiCapabilities.ExpandCollapse))
            {
                var pattern = (ExpandCollapsePattern)element.GetCurrentPattern(ExpandCollapsePattern.Pattern);
                if (pattern.Current.ExpandCollapseState == ExpandCollapseState.Expanded)
                {
                    pattern.Collapse();
                    return new UiActionResult(UiActionMethod.Collapsed, $"Collapsed {target.Describe()}.");
                }

                pattern.Expand();
                return new UiActionResult(UiActionMethod.Expanded, $"Expanded {target.Describe()}.");
            }

            return new UiActionResult(UiActionMethod.NeedsPointer, $"{target.Describe()} has no accessible action.");
        }
        catch (Exception ex) when (WindowTextReader.IsUiaFailure(ex))
        {
            return new UiActionResult(UiActionMethod.Failed, $"Couldn't act on {target.Describe()}: {ex.Message}");
        }
    }

    /// <summary>Sets the text through the value pattern and reads it back to confirm.</summary>
    public static UiActionResult SetText(UiElementRef target, string text)
    {
        if (target.IsPassword)
        {
            return new UiActionResult(UiActionMethod.Failed, "I never type into password fields.");
        }

        if (!target.Capabilities.HasFlag(UiCapabilities.EditValue))
        {
            return new UiActionResult(UiActionMethod.NeedsKeyboard, $"{target.Describe()} only accepts typed text.");
        }

        try
        {
            var pattern = (ValuePattern)target.Element.GetCurrentPattern(ValuePattern.Pattern);
            pattern.SetValue(text);
            string now = pattern.Current.Value ?? string.Empty;
            return Normalize(now) == Normalize(text)
                ? new UiActionResult(UiActionMethod.ValueSet, $"Entered the text into {target.Describe()} and checked it.")
                : new UiActionResult(UiActionMethod.Failed, $"Entered the text into {target.Describe()}, but it now shows something different.");
        }
        catch (Exception ex) when (WindowTextReader.IsUiaFailure(ex))
        {
            return new UiActionResult(UiActionMethod.NeedsKeyboard, $"{target.Describe()} refused the text through accessibility ({ex.Message}).");
        }
    }

    public static UiActionResult Scroll(AutomationElement scope, string direction)
    {
        try
        {
            bool vertical = direction is "up" or "down";
            AutomationElement? scrollable = FindScrollable(scope, vertical);
            if (scrollable is null)
            {
                return new UiActionResult(UiActionMethod.NeedsKeyboard, "Nothing here scrolls that way through accessibility.");
            }

            var pattern = (ScrollPattern)scrollable.GetCurrentPattern(ScrollPattern.Pattern);
            switch (direction)
            {
                case "up" when pattern.Current.VerticallyScrollable:
                    pattern.ScrollVertical(ScrollAmount.LargeDecrement);
                    break;
                case "down" when pattern.Current.VerticallyScrollable:
                    pattern.ScrollVertical(ScrollAmount.LargeIncrement);
                    break;
                case "left" when pattern.Current.HorizontallyScrollable:
                    pattern.ScrollHorizontal(ScrollAmount.LargeDecrement);
                    break;
                case "right" when pattern.Current.HorizontallyScrollable:
                    pattern.ScrollHorizontal(ScrollAmount.LargeIncrement);
                    break;
                default:
                    return new UiActionResult(UiActionMethod.Failed, $"That area can't scroll {direction}.");
            }

            return new UiActionResult(UiActionMethod.Scrolled, $"Scrolled {direction}.");
        }
        catch (Exception ex) when (WindowTextReader.IsUiaFailure(ex))
        {
            return new UiActionResult(UiActionMethod.Failed, $"Couldn't scroll: {ex.Message}");
        }
    }

    /// <summary>
    /// Moves keyboard focus to the element and confirms it arrived there (or inside it). Typing after a
    /// false result could land in a different control, so callers must not type then.
    /// </summary>
    public static bool TryFocus(UiElementRef target)
    {
        try
        {
            target.Element.SetFocus();
            for (int attempt = 0; attempt < 10; attempt++)
            {
                if (HasFocusWithin(target.Element))
                {
                    return true;
                }

                Thread.Sleep(30);
            }

            return false;
        }
        catch (Exception ex) when (WindowTextReader.IsUiaFailure(ex))
        {
            return false;
        }
    }

    /// <summary>The name of the element with keyboard focus, if it belongs to this process (for example the selected file).</summary>
    public static string? FocusedItemName(uint processId)
    {
        try
        {
            AutomationElement? focused = AutomationElement.FocusedElement;
            if (focused is null || (uint)focused.Current.ProcessId != processId)
            {
                return null;
            }

            string name = focused.Current.Name ?? string.Empty;
            return name.Length > 0 ? name : null;
        }
        catch (Exception ex) when (WindowTextReader.IsUiaFailure(ex))
        {
            return null;
        }
    }

    /// <summary>
    /// The names of the items selected in a window's lists and trees (for example the files selected
    /// in Explorer), lists first. Works whether or not the window has focus. Tabs are left out: the
    /// selected tab is what the window title already shows.
    /// </summary>
    public static IReadOnlyList<string> SelectedItemNames(nint windowHandle, int max = 20)
    {
        var names = new List<string>();
        try
        {
            AutomationElement root = AutomationElement.FromHandle(windowHandle);
            var selectable = new PropertyCondition(AutomationElement.IsSelectionPatternAvailableProperty, true);
            IEnumerable<AutomationElement> containers = root.FindAll(TreeScope.Subtree, selectable)
                .Cast<AutomationElement>()
                .Select(c => (Element: c, Type: c.Current.ControlType))
                .Where(c => c.Type != ControlType.Tab)
                .OrderBy(c => c.Type == ControlType.List || c.Type == ControlType.DataGrid || c.Type == ControlType.Table ? 0 : 1)
                .Select(c => c.Element)
                .ToList();
            foreach (AutomationElement container in containers)
            {
                if (!container.TryGetCurrentPattern(SelectionPattern.Pattern, out object pattern))
                {
                    continue;
                }

                foreach (AutomationElement item in ((SelectionPattern)pattern).Current.GetSelection())
                {
                    string name = item.Current.Name ?? string.Empty;
                    if (name.Length > 0)
                    {
                        names.Add(name);
                    }

                    if (names.Count >= max)
                    {
                        return names;
                    }
                }
            }
        }
        catch (Exception ex) when (WindowTextReader.IsUiaFailure(ex))
        {
        }

        return names;
    }

    private static bool HasFocusWithin(AutomationElement target)
    {
        AutomationElement? focused = AutomationElement.FocusedElement;
        TreeWalker walker = TreeWalker.RawViewWalker;
        for (int depth = 0; focused is not null && depth < 8; depth++)
        {
            if (Automation.Compare(focused, target))
            {
                return true;
            }

            focused = walker.GetParent(focused);
        }

        return false;
    }

    /// <summary>Where a pointer click would land: the element's clickable point, else the centre of its bounds.</summary>
    public static ScreenPoint? ClickPoint(UiElementRef target)
    {
        try
        {
            if (target.Element.TryGetClickablePoint(out System.Windows.Point point))
            {
                return new ScreenPoint((int)point.X, (int)point.Y);
            }
        }
        catch (Exception ex) when (WindowTextReader.IsUiaFailure(ex))
        {
        }

        return target.Bounds.Width > 0 ? target.Bounds.Center : null;
    }

    /// <summary>
    /// The scope itself if it can scroll that way, otherwise the largest descendant that can.
    /// Many controls expose a scroll pattern they cannot actually use (a one-line text box, say).
    /// </summary>
    private static AutomationElement? FindScrollable(AutomationElement scope, bool vertical)
    {
        if (CanScroll(scope, vertical))
        {
            return scope;
        }

        AutomationElementCollection candidates = scope.FindAll(
            TreeScope.Descendants,
            new PropertyCondition(AutomationElement.IsScrollPatternAvailableProperty, true));

        return candidates
            .Cast<AutomationElement>()
            .Where(e => CanScroll(e, vertical))
            .OrderByDescending(e => e.Current.BoundingRectangle is { IsEmpty: false } r ? r.Width * r.Height : 0)
            .FirstOrDefault();
    }

    private static bool CanScroll(AutomationElement element, bool vertical)
    {
        if (element.GetCurrentPropertyValue(AutomationElement.IsScrollPatternAvailableProperty) is not true)
        {
            return false;
        }

        var pattern = (ScrollPattern)element.GetCurrentPattern(ScrollPattern.Pattern);
        return vertical ? pattern.Current.VerticallyScrollable : pattern.Current.HorizontallyScrollable;
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').TrimEnd();
}
