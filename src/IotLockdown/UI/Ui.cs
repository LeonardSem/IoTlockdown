using IotLockdown.Model;

namespace IotLockdown.UI;

/// <summary>Drobne pomocniki do budowania okien bez projektanta.</summary>
internal static class Ui
{
    public const string AppName = "IOT-Lockdown";

    public static FlowLayoutPanel Row(params Control[] controls) => Flow(FlowDirection.LeftToRight, controls);

    public static FlowLayoutPanel Column(params Control[] controls) => Flow(FlowDirection.TopDown, controls);

    private static FlowLayoutPanel Flow(FlowDirection direction, Control[] controls)
    {
        var panel = new FlowLayoutPanel
        {
            FlowDirection = direction,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Margin = new Padding(0),
        };
        panel.Controls.AddRange(controls);
        return panel;
    }

    public static Label Text(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Margin = new Padding(3, 7, 8, 3),
    };

    public static Button Btn(string text, EventHandler? click = null)
    {
        var button = new Button
        {
            Text = text,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(8, 3, 8, 3),
            Margin = new Padding(3, 3, 6, 3),
        };
        if (click != null) button.Click += click;
        return button;
    }

    public static ComboBox ProtoCombo(RuleProto value)
    {
        var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 100 };
        // Kolejność zgodna z enum RuleProto
        combo.Items.AddRange(new object[] { "TCP i UDP", "TCP", "UDP" });
        combo.SelectedIndex = (int)value;
        return combo;
    }

    public static string ProtoName(RuleProto proto) => proto switch
    {
        RuleProto.Tcp => "TCP",
        RuleProto.Udp => "UDP",
        _ => "TCP i UDP",
    };

    /// <summary>Okno dialogowe o rozmiarze dopasowanym do zawartości, z wierszami etykieta + pole.</summary>
    public static void BuildDialog(Form form, string title, Button ok, params (string Label, Control Field)[] rows)
    {
        var cancel = Btn("Anuluj");
        cancel.DialogResult = DialogResult.Cancel;

        var grid = new TableLayoutPanel
        {
            ColumnCount = 2,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(12),
        };
        foreach (var (label, field) in rows)
        {
            grid.Controls.Add(Text(label));
            grid.Controls.Add(field);
        }
        var buttons = Row(ok, cancel);
        buttons.Anchor = AnchorStyles.Right;
        buttons.Margin = new Padding(0, 12, 0, 0);
        grid.Controls.Add(new Label { AutoSize = true });
        grid.Controls.Add(buttons);

        form.Text = title;
        form.Controls.Add(grid);
        form.AutoSize = true;
        form.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        form.FormBorderStyle = FormBorderStyle.FixedDialog;
        form.MaximizeBox = form.MinimizeBox = false;
        form.ShowInTaskbar = false;
        form.StartPosition = FormStartPosition.CenterParent;
        form.AcceptButton = ok;
        form.CancelButton = cancel;
    }

    public static void Error(IWin32Window? owner, string text) =>
        MessageBox.Show(owner, text, AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);

    public static void Info(IWin32Window? owner, string text) =>
        MessageBox.Show(owner, text, AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);

    public static bool Ask(IWin32Window? owner, string text) =>
        MessageBox.Show(owner, text, AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2) == DialogResult.Yes;
}
