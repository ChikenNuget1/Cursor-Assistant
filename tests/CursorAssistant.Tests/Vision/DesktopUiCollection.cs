namespace CursorAssistant.Tests.Vision;

/// <summary>
/// Tests that show real windows, read them through UI Automation, or capture the screen run one at a
/// time: in parallel, one test's window can take focus or cover another's.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class DesktopUiCollection
{
    public const string Name = "Desktop UI";
}
