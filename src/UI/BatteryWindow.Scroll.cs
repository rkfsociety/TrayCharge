using System.Drawing.Drawing2D;

namespace BluetoothBatteryTray;

// The viewport clips a single content panel. It never uses AutoScroll, so
// WinForms cannot reveal a focused child by unexpectedly changing its offset.
internal sealed partial class BatteryWindow
{
    private sealed class DeviceListViewport : Panel
    {
        private readonly Panel content;
        private readonly ScrollRail rail;
        private int offset;
        private int contentHeight;
        private int wheelRemainder;
        private bool layingOut;

        public DeviceListViewport()
        {
            AutoScroll = false;
            DoubleBuffered = true;
            SetStyle(ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);
            TabStop = true;
            AccessibleRole = AccessibleRole.List;

            content = new Panel { AutoScroll = false, BackColor = Canvas, TabStop = false };
            rail = new ScrollRail(this) { BackColor = Canvas, TabStop = false, Visible = false };
            Controls.Add(content);
            Controls.Add(rail);
            rail.BringToFront();
        }

        private int ScalePx(int value) => Math.Max(1, (int)Math.Round(value * DeviceDpi / 96d));
        private int MaxOffset => DeviceScrollMath.MaxOffset(contentHeight, ClientSize.Height);

        internal void ReplaceCards(IEnumerable<Control> items, bool preserveOffset)
        {
            var previous = preserveOffset ? offset : 0;
            SuspendLayout();
            content.SuspendLayout();
            try
            {
                foreach (Control old in content.Controls.Cast<Control>().ToArray())
                {
                    content.Controls.Remove(old);
                    old.Dispose();
                }
                foreach (var card in items)
                {
                    content.Controls.Add(card);
                    WireCardFocus(card);
                }
                offset = previous;
            }
            finally
            {
                content.ResumeLayout(false);
                ResumeLayout(false);
            }
            LayoutCards();
        }

        private void WireCardFocus(Control control)
        {
            control.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left) Focus(); };
            foreach (Control child in control.Controls)
                WireCardFocus(child);
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            LayoutCards();
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            LayoutCards();
        }

        private void LayoutCards()
        {
            if (content is null || rail is null || layingOut)
                return;
            layingOut = true;
            content.SuspendLayout();
            try
            {
                var gap = ScalePx(8);
                var children = content.Controls.Cast<Control>().ToArray();
                // Do not count the gap after the last card.
                contentHeight = children.Sum(card => card.Height) + Math.Max(0, children.Length - 1) * gap;
                var overflow = MaxOffset > 0;
                var railWidth = overflow ? ScalePx(14) : 0;
                var width = Math.Max(0, ClientSize.Width - railWidth);
                var y = 0;
                foreach (var card in children)
                {
                    card.SetBounds(0, y, width, card.Height);
                    y += card.Height + gap;
                }
                offset = Math.Clamp(offset, 0, MaxOffset);
                content.SetBounds(0, -offset, width, Math.Max(contentHeight, ClientSize.Height));
                rail.SetBounds(width, 0, railWidth, ClientSize.Height);
                rail.Visible = overflow;
                rail.BringToFront();
                rail.Invalidate();
                Invalidate();
            }
            finally
            {
                content.ResumeLayout(false);
                layingOut = false;
            }
        }

        private void SetOffset(int value)
        {
            var next = Math.Clamp(value, 0, MaxOffset);
            if (next == offset)
                return;
            offset = next;
            content.Top = -offset;
            rail.Invalidate();
        }

        internal void ScrollWheel(int delta)
        {
            if (MaxOffset == 0)
            {
                wheelRemainder = 0;
                return;
            }

            // Accumulate high-resolution wheel deltas rather than discarding
            // sub-notch mouse/trackpad events.
            wheelRemainder += delta;
            var notches = wheelRemainder / 120;
            wheelRemainder %= 120;
            var lines = SystemInformation.MouseWheelScrollLines;
            var step = lines < 0 ? Math.Max(1, ClientSize.Height - ScalePx(20)) : ScalePx(16) * lines;
            if (notches != 0 && step != 0)
                SetOffset(offset - notches * step);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (e is HandledMouseEventArgs { Handled: true })
                return;
            ScrollWheel(e.Delta);
            if (e is HandledMouseEventArgs handled)
                handled.Handled = true;
        }

        protected override bool IsInputKey(Keys keyData) =>
            (keyData & Keys.KeyCode) is Keys.Up or Keys.Down or Keys.PageUp or Keys.PageDown or Keys.Home or Keys.End
            || base.IsInputKey(keyData);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            var page = Math.Max(1, ClientSize.Height - ScalePx(16));
            var target = e.KeyCode switch
            {
                Keys.Up => offset - ScalePx(36),
                Keys.Down => offset + ScalePx(36),
                Keys.PageUp => offset - page,
                Keys.PageDown => offset + page,
                Keys.Home => 0,
                Keys.End => MaxOffset,
                _ => (int?)null
            };
            if (target is int next)
            {
                SetOffset(next);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            else
                base.OnKeyDown(e);
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); rail.Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); rail.Invalidate(); }

        private sealed class ScrollRail : Control
        {
            private readonly DeviceListViewport owner;
            private bool hovered;
            private bool dragging;
            private int grabOffset;

            internal ScrollRail(DeviceListViewport owner)
            {
                this.owner = owner;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                Cursor = Cursors.Hand;
                AccessibleName = "Прокрутка списка устройств";
                AccessibleRole = AccessibleRole.ScrollBar;
            }

            private (int Top, int Length) Thumb() =>
                DeviceScrollMath.Thumb(owner.contentHeight, owner.ClientSize.Height, Height, owner.offset, owner.ScalePx(28));

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                if (Width < 2 || Height < 1 || owner.MaxOffset == 0)
                    return;
                var (top, length) = Thumb();
                var width = Math.Min(Width, owner.ScalePx(6));
                var x = (Width - width) / 2f;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using var track = Rounded(new RectangleF(x, 0, width, Height), width / 2f);
                using var trackBrush = new SolidBrush(SystemInformation.HighContrast ? SystemColors.Control : Color.FromArgb(31, 40, 54));
                e.Graphics.FillPath(trackBrush, track);
                using var thumb = Rounded(new RectangleF(x, top, width, length), width / 2f);
                var color = SystemInformation.HighContrast ? SystemColors.WindowText
                    : dragging ? Mint : hovered || owner.Focused ? Color.FromArgb(112, 153, 165) : Color.FromArgb(74, 91, 109);
                using var brush = new SolidBrush(color);
                e.Graphics.FillPath(brush, thumb);
            }

            protected override void OnMouseEnter(EventArgs e) { hovered = true; base.OnMouseEnter(e); Invalidate(); }
            protected override void OnMouseLeave(EventArgs e) { hovered = false; base.OnMouseLeave(e); Invalidate(); }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left || owner.MaxOffset == 0)
                    return;
                owner.Focus();
                var (top, length) = Thumb();
                if (e.Y >= top && e.Y < top + length)
                {
                    grabOffset = e.Y - top;
                    dragging = true;
                    Capture = true;
                }
                else
                {
                    var page = Math.Max(1, owner.ClientSize.Height - owner.ScalePx(16));
                    owner.SetOffset(owner.offset + (e.Y < top ? -page : page));
                }
                Invalidate();
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (!dragging)
                    return;
                var (_, length) = Thumb();
                owner.SetOffset(DeviceScrollMath.OffsetFromThumb(e.Y - grabOffset, Height - length, owner.MaxOffset));
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                if (e.Button == MouseButtons.Left)
                {
                    dragging = false;
                    Capture = false;
                    Invalidate();
                }
            }

            protected override void OnMouseCaptureChanged(EventArgs e)
            {
                base.OnMouseCaptureChanged(e);
                if (!Capture)
                {
                    dragging = false;
                    Invalidate();
                }
            }
        }
    }
}
