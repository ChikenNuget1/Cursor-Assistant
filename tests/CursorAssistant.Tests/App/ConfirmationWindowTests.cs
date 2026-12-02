using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using CursorAssistant.App.Confirmation;
using CursorAssistant.Core.Actions;
using CursorAssistant.Security.Gateway;
using CursorAssistant.Tests.Vision;

namespace CursorAssistant.Tests.App;

[Collection(DesktopUiCollection.Name)]
public sealed class ConfirmationWindowTests
{
    [Fact]
    public void The_allow_button_cannot_be_pressed_through_ui_automation_or_the_instant_the_dialog_appears()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var request = new ConfirmationRequest(Guid.NewGuid(), "ui.click", "Click 'Delete' (button) in notepad", RiskLevel.Destructive, new Dictionary<string, string> { ["element"] = "#4" }, null);
                var window = new ConfirmationWindow(request, TimeSpan.FromSeconds(60));
                bool? decided = null;
                window.Decided += (_, approved) => decided = approved;

                var allow = (ApprovalButton)window.FindName("AllowButton");
                AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(allow);
                Assert.Equal(AutomationControlType.Button, peer.GetAutomationControlType());
                Assert.Equal("Allow once", peer.GetName());
                Assert.Null(peer.GetPattern(PatternInterface.Invoke));

                // The Deny button stays an ordinary, fully accessible button.
                var deny = FindDeny(window);
                Assert.NotNull(UIElementAutomationPeer.CreatePeerForElement(deny).GetPattern(PatternInterface.Invoke));

                // Not yet armed: a press is ignored rather than approving.
                allow.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, allow));
                Assert.Null(decided);

                window.Close();
                Assert.False(decided);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (failure is not null)
        {
            throw new Xunit.Sdk.XunitException(failure.ToString());
        }
    }

    private static Button FindDeny(ConfirmationWindow window)
    {
        window.ApplyTemplate();
        var queue = new Queue<DependencyObject>([window]);
        while (queue.Count > 0)
        {
            DependencyObject node = queue.Dequeue();
            if (node is Button { Content: "Deny" } button)
            {
                return button;
            }

            foreach (object child in LogicalTreeHelper.GetChildren(node))
            {
                if (child is DependencyObject d)
                {
                    queue.Enqueue(d);
                }
            }
        }

        throw new InvalidOperationException("No Deny button.");
    }
}
