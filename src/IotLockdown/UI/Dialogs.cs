using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using IotLockdown.Core;
using IotLockdown.Model;

namespace IotLockdown.UI;

internal sealed class ProgramRuleDialog : Form
{
    private readonly TextBox _path = new() { Width = 420 };
    private readonly TextBox _name = new() { Width = 260 };
    private readonly RadioButton _internet = new() { Text = "Internet i LAN (pełny dostęp)", AutoSize = true };
    private readonly RadioButton _lan = new() { Text = "Tylko sieć lokalna", AutoSize = true };
    private readonly RadioButton _address = new() { Text = "Tylko adres:", AutoSize = true };
    private readonly TextBox _addresses = new() { Width = 220 };
    private readonly ComboBox _proto;
    private readonly TextBox _ports = new() { Width = 180 };
    private readonly CheckBox _inbound = new() { Text = "Przyjmuj połączenia przychodzące", AutoSize = true };
    private readonly bool _enabled;

    public List<ProgramRule> Results { get; } = new();

    public ProgramRuleDialog(ProgramRule? rule, string title)
    {
        rule ??= new ProgramRule();
        _enabled = rule.Enabled;
        _path.Text = rule.Path;
        _name.Text = rule.Name;
        _internet.Checked = rule.Scope == RuleScope.Internet;
        _lan.Checked = rule.Scope == RuleScope.Lan;
        _address.Checked = rule.Scope == RuleScope.Address;
        _addresses.Text = rule.Addresses;
        _proto = Ui.ProtoCombo(rule.Protocol);
        _ports.Text = rule.Ports;
        _inbound.Checked = rule.Inbound;

        var ok = Ui.Btn("Zapisz", OnOk);
        Ui.BuildDialog(this, title, ok,
            ("Ścieżka:", Ui.Row(_path, Ui.Btn("Przeglądaj...", OnBrowse))),
            ("Nazwa:", _name),
            ("Zasięg:", Ui.Column(_internet, _lan, Ui.Row(_address, _addresses))),
            ("Porty:", Ui.Row(_proto, _ports, Ui.Text("puste = wszystkie; np. 7777,7780-7790"))),
            ("", _inbound));

        foreach (var radio in new[] { _internet, _lan, _address }) radio.CheckedChanged += (_, _) => UpdateEnabled();
        _path.TextChanged += (_, _) => UpdateEnabled();
        UpdateEnabled();
    }

    private string[] SelectedPaths =>
        _path.Text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Trim('"')).ToArray();

    private void UpdateEnabled()
    {
        _addresses.Enabled = _address.Checked;
        _proto.Enabled = _ports.Enabled = !_internet.Checked;
        // Przy kilku plikach nazwy są nadawane automatycznie
        _name.Enabled = SelectedPaths.Length <= 1;
    }

    private void OnBrowse(object? sender, EventArgs e)
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Wybierz programy",
            Filter = "Programy (*.exe)|*.exe",
            Multiselect = true,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _path.Text = string.Join("; ", dialog.FileNames);
        if (dialog.FileNames.Length == 1 && _name.Text.Trim().Length == 0)
            _name.Text = DefaultName(dialog.FileNames[0]);
    }

    public static string DefaultName(string path)
    {
        try
        {
            var description = FileVersionInfo.GetVersionInfo(path).FileDescription;
            if (!string.IsNullOrWhiteSpace(description)) return description.Trim().Replace('|', '-');
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return Path.GetFileNameWithoutExtension(path);
    }

    private void OnOk(object? sender, EventArgs e)
    {
        var paths = SelectedPaths;
        if (paths.Length == 0) { Ui.Error(this, "Wskaż plik programu."); return; }
        var missing = paths.FirstOrDefault(p => !File.Exists(p));
        if (missing != null) { Ui.Error(this, $"Plik nie istnieje:\n{missing}"); return; }
        foreach (var path in paths)
            if (InputCheck.ProgramError(path) is { } error) { Ui.Error(this, $"{path}\n\n{error}"); return; }
        if (paths.Length == 1 && InputCheck.NameError(_name.Text) is { } nameError) { Ui.Error(this, nameError); return; }
        if (paths.Length == 1 && _name.Text.Trim().Length == 0) _name.Text = DefaultName(paths[0]);
        if (_address.Checked && !InputCheck.Addresses(_addresses.Text))
        {
            Ui.Error(this, "Podaj poprawny adres IP (kilka adresów oddziel przecinkami), np. 192.168.1.50");
            return;
        }
        if (!_internet.Checked && !InputCheck.Ports(_ports.Text))
        {
            Ui.Error(this, "Niepoprawne porty. Przykłady: 7777   7777,7778   7780-7790");
            return;
        }

        foreach (var path in paths)
            Results.Add(new ProgramRule
            {
                Enabled = _enabled,
                Path = Path.GetFullPath(path),
                Name = paths.Length == 1 ? _name.Text.Trim() : DefaultName(path),
                Scope = _internet.Checked ? RuleScope.Internet : _lan.Checked ? RuleScope.Lan : RuleScope.Address,
                Addresses = _address.Checked ? InputCheck.Normalize(_addresses.Text) : "",
                Protocol = _internet.Checked ? RuleProto.Both : (RuleProto)_proto.SelectedIndex,
                Ports = _internet.Checked ? "" : InputCheck.Normalize(_ports.Text),
                Inbound = _inbound.Checked,
            });
        DialogResult = DialogResult.OK;
    }
}

internal sealed class AddressRuleDialog : Form
{
    private readonly TextBox _name = new() { Width = 260 };
    private readonly TextBox _address = new() { Width = 260 };
    private readonly ComboBox _proto;
    private readonly TextBox _ports = new() { Width = 180 };
    private readonly CheckBox _inbound = new() { Text = "Przyjmuj też połączenia przychodzące z tego adresu", AutoSize = true };
    private readonly bool _enabled;

    public AddressRule? Result { get; private set; }

    public AddressRuleDialog(AddressRule? rule, string title)
    {
        rule ??= new AddressRule();
        _enabled = rule.Enabled;
        _name.Text = rule.Name;
        _address.Text = rule.Address;
        _proto = Ui.ProtoCombo(rule.Protocol);
        _ports.Text = rule.Ports;
        _inbound.Checked = rule.Inbound;

        Ui.BuildDialog(this, title, Ui.Btn("Zapisz", OnOk),
            ("Nazwa:", _name),
            ("Adres:", Ui.Row(_address, Ui.Text("np. 192.168.1.103"))),
            ("Porty:", Ui.Row(_proto, _ports, Ui.Text("puste = wszystkie"))),
            ("", _inbound),
            ("", Ui.Text("Każdy program na tym komputerze będzie mógł łączyć się z tym adresem.")));
    }

    private void OnOk(object? sender, EventArgs e)
    {
        if (_name.Text.Trim().Length == 0) { Ui.Error(this, "Podaj nazwę reguły."); return; }
        if (InputCheck.NameError(_name.Text) is { } nameError) { Ui.Error(this, nameError); return; }
        if (!InputCheck.Addresses(_address.Text))
        {
            Ui.Error(this, "Podaj poprawny adres IP, np. 192.168.1.103 albo 192.168.1.0/24");
            return;
        }
        if (!InputCheck.Ports(_ports.Text)) { Ui.Error(this, "Niepoprawne porty. Przykłady: 4352   80,443   7000-7010"); return; }
        if (InputCheck.OpensWebToInternet(_address.Text, _ports.Text, (RuleProto)_proto.SelectedIndex) && !Ui.Ask(this,
                "Ta reguła otwiera porty 80/443 do adresu w internecie dla WSZYSTKICH programów i usług, " +
                "także aktualizacji Windows.\n\nZapisać mimo to?")) return;

        Result = new AddressRule
        {
            Enabled = _enabled,
            Name = _name.Text.Trim(),
            Address = InputCheck.Normalize(_address.Text),
            Protocol = (RuleProto)_proto.SelectedIndex,
            Ports = InputCheck.Normalize(_ports.Text),
            Inbound = _inbound.Checked,
        };
        DialogResult = DialogResult.OK;
    }
}

internal sealed class PasswordDialog : Form
{
    private readonly TextBox _first = new() { Width = 240, UseSystemPasswordChar = true };
    private readonly TextBox _second = new() { Width = 240, UseSystemPasswordChar = true };
    private readonly bool _setting;

    public string Password => _first.Text;

    /// <param name="setting">true = ustawianie nowego hasła (dwa pola), false = pytanie o hasło.</param>
    public PasswordDialog(bool setting)
    {
        _setting = setting;
        var ok = Ui.Btn("OK", OnOk);
        if (setting)
            Ui.BuildDialog(this, "Nowe hasło", ok, ("Hasło:", _first), ("Powtórz:", _second));
        else
            Ui.BuildDialog(this, Ui.AppName, ok, ("Hasło:", _first));
        ShowInTaskbar = !setting;
        StartPosition = setting ? FormStartPosition.CenterParent : FormStartPosition.CenterScreen;
    }

    private void OnOk(object? sender, EventArgs e)
    {
        if (_setting && _first.Text.Length < 4) { Ui.Error(this, "Hasło musi mieć co najmniej 4 znaki."); return; }
        if (_setting && _first.Text != _second.Text) { Ui.Error(this, "Hasła nie są takie same."); return; }
        DialogResult = DialogResult.OK;
    }
}

internal sealed class SettingsDialog : Form
{
    private readonly CheckBox _ntp = new() { Text = "Zezwól na synchronizację czasu (NTP, UDP 123)", AutoSize = true };
    private readonly CheckBox _ping = new() { Text = "Zezwól na ping (wychodzący oraz odpowiedź na ping z sieci lokalnej)", AutoSize = true };
    private readonly Label _passwordState = Ui.Text("");
    private readonly Button _removePassword;
    private readonly AppSettings _settings;

    public SettingsDialog(AppSettings settings)
    {
        _settings = settings;
        _ntp.Checked = settings.AllowNtp;
        _ping.Checked = settings.AllowPing;
        _removePassword = Ui.Btn("Usuń hasło", (_, _) => SetPassword(null));

        var ok = Ui.Btn("OK", (_, _) =>
        {
            _settings.AllowNtp = _ntp.Checked;
            _settings.AllowPing = _ping.Checked;
            DialogResult = DialogResult.OK;
        });
        Ui.BuildDialog(this, "Ustawienia", ok,
            ("Sieć:", Ui.Column(_ntp, _ping,
                Ui.Text("DNS i DHCP są wykrywane automatycznie z ustawień karty sieciowej."),
                Ui.Text("IPv6 jest przy włączonej blokadzie zawsze wyłączone. O Windows Update program pyta przy włączaniu."))),
            ("Hasło:", Ui.Column(_passwordState, Ui.Row(Ui.Btn("Ustaw / zmień hasło...", OnSetPassword), _removePassword),
                Ui.Text("Hasło chroni okno programu przed przypadkową zmianą.\nNie zabezpiecza przed administratorem Windows."))));
        UpdatePasswordState();
    }

    private void OnSetPassword(object? sender, EventArgs e)
    {
        using var dialog = new PasswordDialog(setting: true);
        if (dialog.ShowDialog(this) == DialogResult.OK) SetPassword(Core.Password.Hash(dialog.Password));
    }

    /// <summary>Hasło zapisywane jest od razu, niezależnie od przycisku Zastosuj.</summary>
    private void SetPassword(string? hash)
    {
        try
        {
            LockdownEngine.SavePasswordHash(hash);
            _settings.PasswordHash = hash;
            UpdatePasswordState();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Ui.Error(this, $"Nie udało się zapisać hasła: {ex.Message}");
        }
    }

    private void UpdatePasswordState()
    {
        var set = _settings.PasswordHash != null;
        _passwordState.Text = set ? "Hasło jest ustawione." : "Hasło nie jest ustawione.";
        _removePassword.Enabled = set;
    }
}

/// <summary>Pytanie o Windows Update przed włączeniem blokady lub zastosowaniem zmian.</summary>
internal sealed class UpdateChoiceDialog : Form
{
    private readonly RadioButton _block = new() { Text = "Wyłącz aktualizacje (zalecane)", AutoSize = true };
    private readonly RadioButton _allow = new() { Text = "Zostaw aktualizacje włączone i przepuść je przez zaporę", AutoSize = true };

    public bool BlockUpdates => _block.Checked;

    public UpdateChoiceDialog(bool blockUpdates, bool firstTime)
    {
        _block.Checked = blockUpdates;
        _allow.Checked = !blockUpdates;
        var note = Ui.Text("\"Włączone\" otwiera dla svchost.exe porty TCP 80 i 443 do całego internetu.\n" +
                           "Korzystać z nich będą także inne usługi Windows, nie tylko Windows Update.");
        note.ForeColor = Color.Firebrick;
        var rows = new List<(string, Control)>
        {
            ("Windows Update:", Ui.Column(_block, _allow)),
            ("", note),
        };
        if (firstTime)
            rows.Add(("", Ui.Text("Jeśli nie potwierdzisz zmian w ciągu 60 s, wróci cały stan sprzed blokady,\n" +
                                  "łącznie z aktualizacjami.")));
        Ui.BuildDialog(this, "Aktualizacje Windows", Ui.Btn("Dalej", (_, _) => DialogResult = DialogResult.OK), rows.ToArray());
    }
}

internal sealed class RollbackDialog : Form
{
    private readonly RadioButton _keep = new() { Text = "Wycofaj zaporę, aktualizacje zostaw wyłączone", AutoSize = true, Checked = true };
    private readonly RadioButton _all = new() { Text = "Przywróć wszystko, także aktualizacje", AutoSize = true };

    public bool KeepUpdatesBlocked => _keep.Checked;

    public RollbackDialog()
    {
        Ui.BuildDialog(this, "Wycofaj blokadę", Ui.Btn("Wycofaj", (_, _) => DialogResult = DialogResult.OK),
            ("Zakres:", Ui.Column(_keep, _all)),
            ("", Ui.Text("Zapora i IPv6 wrócą do stanu sprzed blokady. Lista dozwolonych programów zostanie zachowana.\n" +
                         "Przy pierwszej opcji strażnik nadal pilnuje, żeby Windows się nie aktualizował.")));
    }
}

/// <summary>Po zastosowaniu zmian: 60 s na potwierdzenie. Zamknięcie okna lub upływ czasu = powrót.</summary>
internal sealed class ConfirmCountdownDialog : Form
{
    private readonly Label _countdown = new() { AutoSize = true, Font = new Font(SystemFonts.MessageBoxFont!.FontFamily, 12, FontStyle.Bold) };
    private readonly Label _dns = Ui.Text("Test DNS: sprawdzanie...");
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    private int _left = LockdownEngine.ConfirmSeconds;

    public ConfirmCountdownDialog(bool dnsConfigured)
    {
        var ok = Ui.Btn("Potwierdź - zachowaj zmiany");
        ok.DialogResult = DialogResult.OK;
        Ui.BuildDialog(this, "Potwierdź zmiany", ok,
            ("", _countdown),
            ("", Ui.Text("Zmiany w zaporze są już aktywne. Jeśli nadal widzisz to okno (także przez zdalny pulpit),\n" +
                         "wszystko działa - potwierdź. Bez potwierdzenia poprzedni stan wróci automatycznie.")),
            ("", _dns));
        ((Button)CancelButton!).Text = "Cofnij teraz";
        AcceptButton = null; // Enter nie może potwierdzić przypadkiem

        _timer.Tick += (_, _) =>
        {
            if (--_left <= 0) DialogResult = DialogResult.Cancel;
            else UpdateText();
        };
        UpdateText();
        Shown += async (_, _) =>
        {
            _timer.Start();
            var result = dnsConfigured ? await TestDns() : "pominięty - karta sieciowa nie ma serwera DNS";
            if (!IsDisposed) _dns.Text = "Test DNS: " + result;
        };
        FormClosed += (_, _) => _timer.Dispose();
    }

    private void UpdateText() => _countdown.Text = $"Automatyczny powrót za {_left} s";

    private static async Task<string> TestDns()
    {
        try
        {
            DnsFlushResolverCache(); // bez tego odpowiedź mogłaby pochodzić z pamięci podręcznej
            var lookup = Dns.GetHostAddressesAsync("example.com");
            if (await Task.WhenAny(lookup, Task.Delay(8000)) != lookup) return "NIE DZIAŁA - brak odpowiedzi serwera DNS";
            return $"działa (example.com = {(await lookup).FirstOrDefault()})";
        }
        catch (Exception ex) when (ex is System.Net.Sockets.SocketException or EntryPointNotFoundException or DllNotFoundException)
        {
            return $"NIE DZIAŁA - {ex.Message}";
        }
    }

    [DllImport("dnsapi.dll")]
    private static extern bool DnsFlushResolverCache();
}
