using System.Drawing;

namespace BluetoothBatteryTray;

internal static class TrayMenuStyle
{
    internal static void Apply(ContextMenuStrip menu)
    {
        if (SystemInformation.HighContrast) return;
        menu.BackColor = TrayTheme.Surface;
        menu.ForeColor = TrayTheme.Text;
        menu.Renderer = new Renderer();
        menu.ItemAdded += (_, e) =>
        {
            if (e.Item is { } item)
            {
                item.ForeColor = TrayTheme.Text;
                if (item is ToolStripMenuItem) item.Padding = new Padding(0, 4, 0, 4);
            }
        };
    }

    private sealed class Renderer : ToolStripProfessionalRenderer
    {
        internal Renderer() : base(new Palette()) { RoundedEdges = false; }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = !e.Item.Enabled ? TrayTheme.Muted : e.Item.Selected ? TrayTheme.Accent : TrayTheme.Text;
            base.OnRenderItemText(e);
        }
    }

    private sealed class Palette : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => TrayTheme.Surface;
        public override Color ImageMarginGradientBegin => TrayTheme.Surface;
        public override Color ImageMarginGradientMiddle => TrayTheme.Surface;
        public override Color ImageMarginGradientEnd => TrayTheme.Surface;
        public override Color MenuBorder => TrayTheme.Border;
        public override Color MenuItemBorder => TrayTheme.Border;
        public override Color MenuItemSelected => TrayTheme.Elevated;
        public override Color MenuItemSelectedGradientBegin => TrayTheme.Elevated;
        public override Color MenuItemSelectedGradientEnd => TrayTheme.Elevated;
        public override Color SeparatorDark => TrayTheme.Border;
        public override Color SeparatorLight => TrayTheme.Surface;
        public override Color CheckBackground => TrayTheme.Elevated;
        public override Color CheckSelectedBackground => TrayTheme.Elevated;
        public override Color CheckPressedBackground => TrayTheme.Elevated;
    }
}
