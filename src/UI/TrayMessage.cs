using System.Drawing;

namespace BluetoothBatteryTray;

internal static class TrayMessage
{
    internal static DialogResult Show(string message, string title, MessageBoxButtons buttons, MessageBoxIcon icon)
        => Show(null, message, title, buttons, icon);

    internal static DialogResult Show(IWin32Window? owner, string message, string title = "TrayCharge",
        MessageBoxButtons buttons = MessageBoxButtons.OK, MessageBoxIcon icon = MessageBoxIcon.Warning)
    {
        if (SystemInformation.HighContrast || (buttons != MessageBoxButtons.OK && buttons != MessageBoxButtons.YesNo))
            return owner is null ? MessageBox.Show(message, title, buttons, icon) : MessageBox.Show(owner, message, title, buttons, icon);

        using var form = new Form { Text = title, ShowInTaskbar = false, MaximizeBox = false, MinimizeBox = false };
        TrayTheme.Apply(form, 540, 340, 460, 280);
        if (owner is not null) form.StartPosition = FormStartPosition.CenterParent;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20), ColumnCount = 1, RowCount = 3 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        var heading = TrayTheme.Label(icon == MessageBoxIcon.Error ? "Ошибка" : icon == MessageBoxIcon.Warning ? "Внимание" : title, true);
        heading.ForeColor = icon == MessageBoxIcon.Error ? Color.LightCoral : icon == MessageBoxIcon.Warning ? Color.Khaki : TrayTheme.Accent;
        layout.Controls.Add(heading, 0, 0);
        var body = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, WordWrap = true, ScrollBars = ScrollBars.Vertical, Text = message.Replace("\r\n", "\n").Replace("\n", Environment.NewLine), BackColor = TrayTheme.Surface, ForeColor = TrayTheme.Text, BorderStyle = BorderStyle.None, Margin = new Padding(0, 0, 0, 8) };
        TrayTheme.ApplyScrollTheme(body);
        layout.Controls.Add(body, 0, 1);
        var footer = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        var confirm = TrayTheme.Button(buttons == MessageBoxButtons.YesNo ? "Да" : "OK", true);
        confirm.DialogResult = buttons == MessageBoxButtons.YesNo ? DialogResult.Yes : DialogResult.OK;
        footer.Controls.Add(confirm);
        if (buttons == MessageBoxButtons.YesNo)
        {
            var cancel = TrayTheme.Button("Нет");
            cancel.DialogResult = DialogResult.No;
            footer.Controls.Add(cancel);
            form.CancelButton = cancel;
            form.AcceptButton = cancel;
            form.Shown += (_, _) => cancel.Focus();
        }
        else
        {
            form.AcceptButton = confirm;
            form.CancelButton = confirm;
            form.Shown += (_, _) => confirm.Focus();
        }
        layout.Controls.Add(footer, 0, 2);
        form.Controls.Add(layout);
        var result = owner is null ? form.ShowDialog() : form.ShowDialog(owner);
        return buttons == MessageBoxButtons.YesNo && result != DialogResult.Yes ? DialogResult.No : result;
    }
}
