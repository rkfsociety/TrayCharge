using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace BluetoothBatteryTray;

internal sealed partial class BatteryWindow
{
    private bool customChrome;
    private Button? maximizeButton;
    private const int WmNcCalcSize = 0x0083;
    private const int WmNcHitTest = 0x0084;
    private const int WmNcLButtonDown = 0x00A1;
    private const int HtCaption = 2;

    // Keep the native sizable window styles and system menu. Only the visible
    // non-client area is replaced, so Windows still manages moving, sizing,
    // taskbar minimize/restore and the maximized work area.
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (!customChrome)
            return;

        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
        {
            var dark = 1;
            if (DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int)) != 0)
                _ = DwmSetWindowAttribute(Handle, 19, ref dark, sizeof(int));
        }

        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            var round = 2;
            _ = DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
            var color = Color.FromArgb(65, 92, 110);
            var border = color.R | (color.G << 8) | (color.B << 16);
            _ = DwmSetWindowAttribute(Handle, 34, ref border, sizeof(int));
        }

        // A one-pixel DWM frame preserves the compositor's native shadow
        // without clipping the window with a manually assigned Region.
        var margins = new FrameMargins { Left = 1, Right = 1, Top = 1, Bottom = 1 };
        _ = DwmExtendFrameIntoClientArea(Handle, ref margins);
        _ = SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0027);
    }

    private Control CreateTitleBar()
    {
        var bar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 1,
            Margin = Padding.Empty, BackColor = Canvas
        };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 30));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var i = 0; i < 3; i++)
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 36));
        bar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var mark = new BrandMark { Dock = DockStyle.Fill, Margin = new Padding(0, 3, 5, 3) };
        var caption = LabelFor("TrayCharge", OwnFont(10, FontStyle.Bold), Muted);
        bar.Controls.Add(mark, 0, 0);
        bar.Controls.Add(caption, 1, 0);
        bar.Controls.Add(CreateCaptionButton("−", "Свернуть", () => WindowState = FormWindowState.Minimized), 2, 0);
        maximizeButton = CreateCaptionButton("□", "Развернуть", ToggleMaximized);
        bar.Controls.Add(maximizeButton, 3, 0);
        bar.Controls.Add(CreateCaptionButton("×", "Скрыть в трей", Close, true), 4, 0);

        foreach (var target in new Control[] { bar, mark, caption })
            target.MouseDown += (_, args) =>
            {
                if (args.Button != MouseButtons.Left)
                    return;
                if (args.Clicks > 1)
                {
                    ToggleMaximized();
                    return;
                }

                _ = ReleaseCapture();
                _ = SendMessage(Handle, WmNcLButtonDown, new IntPtr(HtCaption), IntPtr.Zero);
            };
        return bar;
    }

    private Button CreateCaptionButton(string glyph, string name, Action action, bool close = false)
    {
        var button = new StyledButton(captionButton: true, closeButton: close)
        {
            Text = glyph, AccessibleName = name, Dock = DockStyle.Fill,
            Margin = new Padding(2, 3, 0, 3), Font = OwnFont(12),
            FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false,
            ForeColor = Ink, BackColor = Canvas
        };
        button.Click += (_, _) => action();
        return button;
    }

    private void ToggleMaximized() =>
        WindowState = WindowState == FormWindowState.Maximized
            ? FormWindowState.Normal : FormWindowState.Maximized;

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (maximizeButton is not null)
        {
            var maximized = WindowState == FormWindowState.Maximized;
            maximizeButton.Text = maximized ? "❐" : "□";
            maximizeButton.AccessibleName = maximized ? "Восстановить размер" : "Развернуть";
        }
        if (customChrome)
            Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (!customChrome || WindowState == FormWindowState.Maximized || ClientSize.Width < 2 || ClientSize.Height < 2)
            return;

        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var shape = new GraphicsPath();
        shape.AddRectangle(new RectangleF(0.5f, 0.5f, ClientSize.Width - 1, ClientSize.Height - 1));
        using var gradient = new LinearGradientBrush(ClientRectangle,
            Color.FromArgb(83, 132, 140), Color.FromArgb(48, 61, 79), LinearGradientMode.ForwardDiagonal);
        using var pen = new Pen(gradient, Math.Max(1, S(1)));
        e.Graphics.DrawPath(pen, shape);
    }

    protected override void WndProc(ref Message m)
    {
        if (customChrome && m.Msg == WmNcCalcSize && m.LParam != IntPtr.Zero)
        {
            // The first RECT is the proposed client bounds for both forms
            // of WM_NCCALCSIZE. Avoid extending over the taskbar when maximized.
            if (IsZoomed(m.HWnd))
            {
                var rect = Marshal.PtrToStructure<NativeRect>(m.LParam);
                var work = Screen.FromRectangle(Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom)).WorkingArea;
                var clipped = Rectangle.Intersect(work, Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom));
                if (!clipped.IsEmpty)
                {
                    rect.Left = clipped.Left;
                    rect.Top = clipped.Top;
                    rect.Right = clipped.Right;
                    rect.Bottom = clipped.Bottom;
                    Marshal.StructureToPtr(rect, m.LParam, false);
                }
            }

            m.Result = IntPtr.Zero;
            return;
        }

        if (customChrome && m.Msg == WmNcHitTest)
        {
            // GET_X/Y_LPARAM semantics: sign-extend both coordinates on
            // multi-monitor desktops (monitors left/above the primary).
            var packed = m.LParam.ToInt64();
            var point = PointToClient(new Point(unchecked((short)packed), unchecked((short)(packed >> 16))));
            if (WindowState != FormWindowState.Maximized)
            {
                var grip = Math.Max(5, S(7));
                var left = point.X < grip;
                var right = point.X >= ClientSize.Width - grip;
                var top = point.Y < grip;
                var bottom = point.Y >= ClientSize.Height - grip;
                var hit = top ? (left ? 13 : right ? 14 : 12)
                    : bottom ? (left ? 16 : right ? 17 : 15)
                    : left ? 10 : right ? 11 : 1;
                m.Result = new IntPtr(hit);
            }
            else
                m.Result = new IntPtr(1);
            return;
        }

        base.WndProc(ref m);
    }

    private sealed class BrandMark : Control
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var size = Math.Min(Width, Height);
            if (size < 2)
                return;
            e.Graphics.DrawIcon(Program.ApplicationIcon,
                new Rectangle((Width - size) / 2, (Height - size) / 2, size, size));
        }
    }

    private sealed class StyledButton : Button
    {
        private readonly bool captionButton;
        private readonly bool closeButton;
        private bool hovered;
        private bool pressed;

        public StyledButton(bool captionButton = false, bool closeButton = false)
        {
            this.captionButton = captionButton;
            this.closeButton = closeButton;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
        }

        protected override void OnMouseEnter(EventArgs e) { hovered = true; base.OnMouseEnter(e); Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { hovered = false; pressed = false; base.OnMouseLeave(e); Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { pressed = e.Button == MouseButtons.Left; base.OnMouseDown(e); Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { pressed = false; base.OnMouseUp(e); Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (SystemInformation.HighContrast)
            {
                base.OnPaint(e);
                return;
            }

            if (Width < 3 || Height < 3)
                return;
            e.Graphics.Clear(Parent?.BackColor ?? Canvas);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var shape = Rounded(new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), 8f * DeviceDpi / 96f);
            var fill = !Enabled ? Surface
                : closeButton && hovered ? Color.FromArgb(130, 48, 61)
                : pressed ? Color.FromArgb(40, 73, 78)
                : hovered ? Color.FromArgb(39, 57, 69)
                : captionButton ? Canvas : Surface;
            using var brush = new SolidBrush(fill);
            e.Graphics.FillPath(brush, shape);
            if (!captionButton || hovered || Focused)
            {
                using var border = new Pen(hovered && !closeButton ? Mint : Border);
                e.Graphics.DrawPath(border, shape);
            }
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle,
                Enabled ? ForeColor : Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            if (Focused && ShowFocusCues)
            {
                var focus = Rectangle.Inflate(ClientRectangle, -4, -4);
                if (focus.Width > 0 && focus.Height > 0)
                    ControlPaint.DrawFocusRectangle(e.Graphics, focus, Ink, fill);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct FrameMargins { public int Left, Right, Top, Bottom; }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref FrameMargins margins);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReleaseCapture();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);
}
