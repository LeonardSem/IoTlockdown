using IotLockdown.Core;
using IotLockdown.Model;

namespace IotLockdown.UI;

/// <summary>Podgląd na żywo zablokowanych połączeń, pogrupowanych po programie, z przyciskiem Zezwól.</summary>
internal sealed class BlockedForm : Form
{
    private readonly BlockedMonitor _monitor = new();
    private readonly ListView _list = new()
    {
        Dock = DockStyle.Fill,
        View = View.Details,
        FullRowSelect = true,
        MultiSelect = false,
        HideSelection = false,
    };
    private readonly ComboBox _filter = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170 };
    private readonly CheckBox _hideSystem = new() { Text = "Ukryj procesy z folderu Windows", AutoSize = true, Margin = new Padding(12, 6, 3, 3) };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    private readonly Action<ProgramRule> _addProgram;
    private readonly Action<AddressRule> _addAddress;
    private readonly string _windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    private string _signature = "";

    public BlockedForm(Action<ProgramRule> addProgram, Action<AddressRule> addAddress)
    {
        _addProgram = addProgram;
        _addAddress = addAddress;

        Text = "Zablokowane połączenia";
        ClientSize = new Size(980, 520);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;

        _filter.Items.AddRange(new object[] { "Wszystkie", "Tylko sieć lokalna", "Tylko internet" });
        _filter.SelectedIndex = 0;
        foreach (var (title, width) in new[]
                 {
                     ("Program", 170), ("Kierunek", 90), ("Protokół", 65), ("Port", 60), ("Adres zdalny", 130),
                     ("Prób", 55), ("Ostatnio", 70), ("Ścieżka", 320),
                 })
            _list.Columns.Add(title, width);

        var top = Ui.Row(Ui.Text("Pokaż:"), _filter, _hideSystem, Ui.Btn("Wyczyść", (_, _) => { _monitor.Clear(); Reload(force: true); }));
        top.Dock = DockStyle.Top;
        top.Padding = new Padding(6);
        var bottom = Ui.Row(Ui.Btn("Zezwól...", OnAllow),
            Ui.Text("Lista pokazuje próby od otwarcia tego okna. Port: zdalny dla wychodzących, lokalny dla przychodzących."));
        bottom.Dock = DockStyle.Bottom;
        bottom.Padding = new Padding(6);

        Controls.Add(_list);
        Controls.Add(top);
        Controls.Add(bottom);

        _filter.SelectedIndexChanged += (_, _) => Reload(force: true);
        _hideSystem.CheckedChanged += (_, _) => Reload(force: true);
        _list.DoubleClick += OnAllow;
        _timer.Tick += (_, _) => Reload(force: false);
        Load += OnLoad;
        FormClosed += (_, _) =>
        {
            _timer.Dispose();
            _monitor.Dispose();
        };
    }

    private void OnLoad(object? sender, EventArgs e)
    {
        try
        {
            _monitor.Start();
            _timer.Start();
        }
        catch (Exception ex)
        {
            Ui.Error(this, $"Nie udało się uruchomić podglądu:\n{ex.Message}");
            Close();
        }
    }

    private void Reload(bool force)
    {
        var entries = _monitor.Entries
            .Where(e => _filter.SelectedIndex switch { 1 => e.IsLan, 2 => !e.IsLan, _ => true })
            .Where(e => !_hideSystem.Checked || !e.Program.StartsWith(_windowsDir, StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.Program).ThenBy(e => e.Inbound).ThenBy(e => e.Protocol).ThenBy(e => e.Port).ThenBy(e => e.RemoteAddress)
            .ToList();

        // Przebudowa tylko po faktycznej zmianie - inaczej lista migocze i gubi zaznaczenie
        var signature = $"{entries.Count}:{entries.Sum(e => (long)e.Count)}";
        if (!force && signature == _signature) return;
        _signature = signature;

        var selected = _list.SelectedItems.Count > 0 ? ((BlockedEntry)_list.SelectedItems[0].Tag!).Key : null;
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var e in entries)
        {
            var item = new ListViewItem(new[]
            {
                e.HasProgramFile ? Path.GetFileName(e.Program) : e.Program,
                e.Inbound ? "przychodzący" : "wychodzący",
                e.ProtocolName, e.Port, e.RemoteAddress, e.Count.ToString(), e.Last.ToString("HH:mm:ss"),
                e.HasProgramFile ? e.Program : "",
            }) { Tag = e };
            _list.Items.Add(item);
            if (e.Key == selected) item.Selected = true;
        }
        _list.EndUpdate();
    }

    private void OnAllow(object? sender, EventArgs e)
    {
        if (_list.SelectedItems.Count == 0) { Ui.Info(this, "Zaznacz wiersz na liście."); return; }
        var entry = (BlockedEntry)_list.SelectedItems[0].Tag!;
        if (entry.HasProgramFile && InputCheck.IsSvchost(entry.Program))
        {
            Ui.Error(this, InputCheck.ProgramError(entry.Program)!);
            return;
        }
        var proto = entry.Protocol switch { 6 => RuleProto.Tcp, 17 => RuleProto.Udp, _ => RuleProto.Both };
        var port = int.TryParse(entry.Port, out var n) && n > 0 && entry.Protocol is 6 or 17 ? entry.Port : "";

        if (entry.HasProgramFile && File.Exists(entry.Program))
        {
            var rule = new ProgramRule
            {
                Path = entry.Program,
                Name = ProgramRuleDialog.DefaultName(entry.Program),
                Scope = entry.IsLan ? RuleScope.Lan : RuleScope.Internet,
                Protocol = proto,
                Ports = entry.IsLan ? port : "",
                Inbound = entry.Inbound,
            };
            using var dialog = new ProgramRuleDialog(rule, "Zezwól programowi");
            if (dialog.ShowDialog(this) == DialogResult.OK) dialog.Results.ForEach(_addProgram);
        }
        else
        {
            var rule = new AddressRule { Address = entry.RemoteAddress, Protocol = proto, Ports = port, Inbound = entry.Inbound };
            using var dialog = new AddressRuleDialog(rule, "Zezwól na adres");
            if (dialog.ShowDialog(this) == DialogResult.OK && dialog.Result != null) _addAddress(dialog.Result);
        }
    }
}
