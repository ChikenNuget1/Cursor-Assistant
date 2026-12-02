using System.Windows;
using System.Windows.Input;
using CursorAssistant.App.Platform;
using CursorAssistant.Core.Desktop;

namespace CursorAssistant.App.Companion;

/// <summary>
/// The floating companion. It never takes focus, so clicking or dragging it does not pull the user
/// out of a game or editor. Drag uses physical cursor coordinates so it works across monitors with
/// different DPI.
/// </summary>
public partial class CompanionWindow : Window
{
    private const int DragThresholdSquared = 16;

    private bool _pressed;
    private bool _dragging;
    private ScreenPoint _pressCursor;
    private ScreenRect _pressBounds;

    public CompanionWindow(ICompanionAppearance appearance)
    {
        InitializeComponent();
        Appearance = appearance;
        AppearanceHost.Content = appearance.View;

        FrameworkElement target = appearance.HitTarget;
        target.MouseLeftButtonDown += OnPress;
        target.MouseMove += OnMove;
        target.MouseLeftButtonUp += OnRelease;
        target.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            MenuRequested?.Invoke(this, EventArgs.Empty);
        };
    }

    public event EventHandler? Clicked;

    public event EventHandler? MenuRequested;

    /// <summary>Raised on every move while the user drags the companion.</summary>
    public event EventHandler? Dragging;

    public event EventHandler? DragCompleted;

    public ICompanionAppearance Appearance { get; }

    public nint Handle { get; private set; }

    public ScreenRect Bounds => OverlayWindow.GetBounds(Handle);

    public void Initialize() => Handle = OverlayWindow.Prepare(this, clickThrough: false);

    public void MoveTo(ScreenPoint position) => OverlayWindow.MoveTo(Handle, position.X, position.Y);

    private void OnPress(object sender, MouseButtonEventArgs e)
    {
        _pressCursor = OverlayWindow.CursorPosition();
        _pressBounds = Bounds;
        _pressed = true;
        _dragging = false;
        Appearance.HitTarget.CaptureMouse();
        e.Handled = true;
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (!_pressed)
        {
            return;
        }

        ScreenPoint now = OverlayWindow.CursorPosition();
        int dx = now.X - _pressCursor.X;
        int dy = now.Y - _pressCursor.Y;
        if (!_dragging && (dx * dx) + (dy * dy) < DragThresholdSquared)
        {
            return;
        }

        _dragging = true;
        MoveTo(new ScreenPoint(_pressBounds.X + dx, _pressBounds.Y + dy));
        Dragging?.Invoke(this, EventArgs.Empty);
    }

    private void OnRelease(object sender, MouseButtonEventArgs e)
    {
        if (!_pressed)
        {
            return;
        }

        _pressed = false;
        Appearance.HitTarget.ReleaseMouseCapture();
        e.Handled = true;

        if (_dragging)
        {
            DragCompleted?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            Clicked?.Invoke(this, EventArgs.Empty);
        }
    }
}
