using System.Windows;
using CursorAssistant.Core;

namespace CursorAssistant.App.Companion;

/// <summary>
/// A visual form for the companion. The orb is the first; others (characters, mascots) implement
/// the same contract and can be swapped without touching the host.
/// </summary>
public interface ICompanionAppearance
{
    /// <summary>The element placed in the companion window.</summary>
    FrameworkElement View { get; }

    /// <summary>The element that receives clicks and drags.</summary>
    FrameworkElement HitTarget { get; }

    void SetState(CompanionState state);

    /// <summary>Shows the current authority level so the user always knows what the assistant may do.</summary>
    void SetMode(OperatingMode mode);

    /// <summary>Privacy and safety indicators: microphone open, screen being read, emergency stop.</summary>
    void SetIndicators(bool microphoneActive, bool stopped);

    /// <summary>Briefly lights the screen indicator after the assistant looked at the screen.</summary>
    void FlashScreenIndicator();
}
