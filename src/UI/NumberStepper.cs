using System.Drawing;

namespace BluetoothBatteryTray;

internal sealed class NumberStepper : UserControl
{
    private readonly int minimum;
    private readonly int maximum;
    private readonly int increment;
    private readonly TextBox input;
    private int value;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal int Value
    {
        get => int.TryParse(input.Text, out var parsed) ? Math.Clamp(parsed, minimum, maximum) : value;
        set
        {
            this.value = Math.Clamp(value, minimum, maximum);
            input.Text = this.value.ToString();
        }
    }

    internal NumberStepper(int minimum, int maximum, int increment)
    {
        this.minimum = minimum;
        this.maximum = maximum;
        this.increment = increment;
        value = minimum;
        Size = new Size(126, 32);
        BackColor = TrayTheme.Elevated;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty, Padding = Padding.Empty };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 30));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 30));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        input = new TextBox { BorderStyle = BorderStyle.None, TextAlign = HorizontalAlignment.Center, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(2), BackColor = TrayTheme.Elevated, ForeColor = TrayTheme.Text, Text = minimum.ToString(), AccessibleName = "Значение" };
        var minus = MakeButton("−", "Уменьшить");
        var plus = MakeButton("+", "Увеличить");
        minus.Click += (_, _) => Value -= increment;
        plus.Click += (_, _) => Value += increment;
        input.Leave += (_, _) => Value = Value;
        input.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Up && e.KeyCode != Keys.Down) return;
            Value += e.KeyCode == Keys.Up ? increment : -increment;
            e.SuppressKeyPress = true;
        };
        layout.Controls.Add(minus, 0, 0);
        layout.Controls.Add(input, 1, 0);
        layout.Controls.Add(plus, 2, 0);
        Controls.Add(layout);
    }

    private static Button MakeButton(string text, string name)
    {
        var button = new Button { Text = text, AccessibleName = name, Dock = DockStyle.Fill, Margin = Padding.Empty, FlatStyle = FlatStyle.Flat, BackColor = TrayTheme.Elevated, ForeColor = TrayTheme.Text, Cursor = Cursors.Hand, UseVisualStyleBackColor = false };
        button.FlatAppearance.BorderColor = TrayTheme.Border;
        button.FlatAppearance.MouseOverBackColor = TrayTheme.Surface;
        return button;
    }
}
