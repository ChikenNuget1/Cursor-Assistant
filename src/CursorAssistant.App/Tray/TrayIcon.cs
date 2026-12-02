using System.Drawing.Drawing2D;
using CursorAssistant.App.Platform;
using CursorAssistant.Core;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace CursorAssistant.App.Tray;

/// <summary>
/// Notification-area icon. Like the companion menu, it is trusted UI: the user changes modes,
/// pauses screen awareness, and stops or resumes the assistant here.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly CompanionHost _host;
    private readonly WinForms.NotifyIcon _icon;
    private readonly Drawing.Icon _normalIcon;
    private readonly Drawing.Icon _stoppedIcon;

    public TrayIcon(CompanionHost host)
    {
        _host = host;
        _normalIcon = CreateIcon(Drawing.Color.FromArgb(0xB4, 0xC4, 0xFF), Drawing.Color.FromArgb(0x42, 0x56, 0xD6));
        _stoppedIcon = CreateIcon(Drawing.Color.FromArgb(0xFF, 0xB4, 0xB4), Drawing.Color.FromArgb(0xC6, 0x28, 0x28));

        _icon = new WinForms.NotifyIcon { Icon = _normalIcon, Visible = true, ContextMenuStrip = new WinForms.ContextMenuStrip() };
        _icon.ContextMenuStrip.Opening += (_, _) => BuildMenu();
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
            {
                _host.SetCompanionVisible(true);
            }
        };

        Refresh();
    }

    public void Refresh()
    {
        bool stopped = _host.IsStopped;
        _icon.Icon = stopped ? _stoppedIcon : _normalIcon;
        _icon.Text = stopped ? "Cursor Assistant: stopped" : $"Cursor Assistant: {_host.Mode.DisplayName()} mode";
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.ContextMenuStrip?.Dispose();
        _icon.Dispose();
        _normalIcon.Dispose();
        _stoppedIcon.Dispose();
    }

    private void BuildMenu()
    {
        WinForms.ToolStripItemCollection items = _icon.ContextMenuStrip!.Items;
        items.Clear();

        items.Add(new WinForms.ToolStripMenuItem(_host.IsStopped ? "Cursor Assistant (stopped)" : $"Cursor Assistant: {_host.Mode.DisplayName()} mode") { Enabled = false });
        items.Add(new WinForms.ToolStripSeparator());

        items.Add(Item("Ask something...", () =>
        {
            _host.SetCompanionVisible(true);
            _host.OpenAskWindow();
        }));
        items.Add(Item("Settings...", _host.OpenSettings));
        items.Add(Item(_host.CompanionVisible ? "Hide companion" : "Show companion", () => _host.SetCompanionVisible(!_host.CompanionVisible)));

        var modes = new WinForms.ToolStripMenuItem("Mode");
        foreach (OperatingMode mode in Enum.GetValues<OperatingMode>())
        {
            var item = Item(CompanionHost.ModeLabel(mode), () => _host.SetModeByUser(mode));
            item.Checked = mode == _host.Mode;
            item.Enabled = mode <= _host.ModeCeiling;
            modes.DropDownItems.Add(item);
        }

        items.Add(modes);

        var awareness = Item("Screen awareness", _host.ToggleScreenAwareness);
        awareness.Checked = _host.ScreenAwarenessEnabled;
        items.Add(awareness);

        items.Add(new WinForms.ToolStripSeparator());
        items.Add(_host.IsStopped
            ? Item("Resume assistant", _host.ResumeByUser)
            : Item($"Emergency stop    {_host.EmergencyStopHotkey}", () => _host.EngageEmergencyStop("tray menu")));
        items.Add(Item("Verify audit log", _host.VerifyAuditLog));
        items.Add(new WinForms.ToolStripSeparator());
        items.Add(Item("Quit", _host.Quit));
    }

    private static WinForms.ToolStripMenuItem Item(string text, Action onClick)
    {
        var item = new WinForms.ToolStripMenuItem(text);
        item.Click += (_, _) => onClick();
        return item;
    }

    private static Drawing.Icon CreateIcon(Drawing.Color centre, Drawing.Color edge)
    {
        using var bitmap = new Drawing.Bitmap(32, 32);
        using (Drawing.Graphics g = Drawing.Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Drawing.Color.Transparent);
            using var path = new GraphicsPath();
            path.AddEllipse(2, 2, 28, 28);
            using var brush = new PathGradientBrush(path)
            {
                CenterColor = centre,
                SurroundColors = [edge],
                CenterPoint = new Drawing.PointF(12, 11),
            };
            g.FillPath(brush, path);
            using var eye = new Drawing.SolidBrush(Drawing.Color.FromArgb(230, 22, 26, 51));
            g.FillEllipse(eye, 11, 12, 4, 7);
            g.FillEllipse(eye, 18, 12, 4, 7);
        }

        nint handle = bitmap.GetHicon();
        try
        {
            using var borrowed = Drawing.Icon.FromHandle(handle);
            return (Drawing.Icon)borrowed.Clone();
        }
        finally
        {
            NativeMethods.DestroyIcon(handle);
        }
    }
}
