using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace CursorAssistant.App.Confirmation;

/// <summary>
/// The approve button. Screen readers still see and announce it, but it exposes no UI Automation
/// Invoke pattern, so no software (including this app's own interaction tools) can press it.
/// Approval needs a real click or key press.
/// </summary>
public sealed class ApprovalButton : Button
{
    protected override AutomationPeer OnCreateAutomationPeer() => new ApprovalButtonPeer(this);

    private sealed class ApprovalButtonPeer(ApprovalButton owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Button;

        protected override string GetClassNameCore() => nameof(ApprovalButton);

        protected override string GetNameCore() => (Owner as ApprovalButton)?.Content as string ?? "Allow once";

        protected override string GetHelpTextCore() => "Approves this one action. Press it with the mouse or keyboard.";

        public override object? GetPattern(PatternInterface patternInterface) => null;
    }
}
