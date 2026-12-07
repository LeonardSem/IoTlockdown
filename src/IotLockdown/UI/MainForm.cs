using IotLockdown.Core;
using IotLockdown.Model;

namespace IotLockdown.UI;

internal sealed class MainForm : Form
{
    private readonly Config _cfg;
    private string _appliedJson;
    private NetState _net = NetworkInfo.Read();
    private bool _filling;
    private BlockedForm? _blocked;

    private readonly Label _status = new() { AutoSize = true, Margin = new Padding(6, 8, 18, 3), Font = new Font(SystemFonts.MessageBoxFont!.FontFamily, 12, FontStyle.Bold) };
    private readonly Button _apply, _rollback, _updates, _edit, _remove;
    private readonly ListView _list = new()
    {
        Dock = DockStyle.Fill,
        View = View.Details,
        CheckBoxes = true,
        FullRowSelect = true,
        MultiSelect = false,
        HideSelection = false,
    };
    private readonly ToolStripStatusLabel _hint = new();
    private readonly Label _warnings = new()
    {
        Dock = DockStyle.Top, AutoSize = true, ForeColor = Color.Firebrick,
        Padding = new Padding(10, 3, 10, 6), Visible = false,
    };

    public MainForm(Config cfg)
    {
        _cfg = cfg;
        _appliedJson = cfg.ToJson();

        Text = Ui.AppName;
        ClientSize = new Size(1060, 540);
        MinimumSize = new Size(920, 380);
        StartPosition = FormStartPosition.CenterScreen;

        _apply = Ui.Btn("Zastosuj zmiany", OnApply);
        _rollback = Ui.Btn("Wycofaj blokadę", OnRollback);
        _updates = Ui.Btn("Wyłącz tylko aktualizacje", OnUpdates);
        _edit = Ui.Btn("Edytuj", OnEdit);
        _remove = Ui.Btn("Usuń", OnRemove);

        var top = Ui.Row(_status, _apply, _rollback, _updates, Ui.Btn("Ustawienia", OnSettings));
        top.Dock = DockStyle.Top;
        top.Padding = new Padding(6);
        var bottom = Ui.Row(Ui.Btn("Dodaj program", OnAddProgram), Ui.Btn("Dodaj adres", OnAddAddress), _edit, _remove,
            Ui.Btn("Pokaż zablokowane połączenia", OnShowBlocked));
        bottom.Dock = DockStyle.Bottom;
        bottom.Padding = new Padding(6);
        var transfer = Ui.Row(Ui.Btn("Eksportuj ustawienia...", OnExport), Ui.Btn("Importuj ustawienia...", OnImport));
        transfer.Dock = DockStyle.Bottom;
        transfer.Padding = new Padding(6, 0, 6, 6);
        var statusBar = new StatusStrip();
        statusBar.Items.Add(_hint);

        foreach (var (title, width) in new[] { ("Typ", 90), ("Nazwa", 170), ("Cel", 350), ("Zasięg", 300) })
            _list.Columns.Add(title, width);
        _list.ItemCheck += OnItemCheck;
        _list.SelectedIndexChanged += (_, _) => UpdateState();
        _list.DoubleClick += OnEdit;

        Controls.Add(_list);
        // Przy dokowaniu do góry kontrolka dodana później leży wyżej - ostrzeżenia trafiają pod przyciski
        Controls.Add(_warnings);
        Controls.Add(top);
        Controls.Add(bottom);
        Controls.Add(transfer);
        Controls.Add(statusBar);

        FormClosing += OnClosing;
        RefreshList();
    }

    private bool Dirty => _cfg.ToJson() != _appliedJson;

    private object? SelectedRule => _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag : null;

    // ---------- lista ----------

    private void RefreshList()
    {
        var selected = SelectedRule;
        _filling = true;
        _list.BeginUpdate();
        _list.Items.Clear();

        if (_net.DnsServers.Count > 0) AddSystemRow("DNS", string.Join(", ", _net.DnsServers) + "  UDP/TCP 53", "wykryty automatycznie");
        else AddSystemRow("DNS", "nie wykryto serwera DNS - nazwy nie będą rozwiązywane", "brak reguły").ForeColor = Color.Firebrick;
        if (_net.Dhcp) AddSystemRow("DHCP", "UDP 67/68", "karta pobiera adres automatycznie");
        AddSystemRow("ICMP", "komunikat o fragmentacji (wymagany przy LTE)", "tylko przychodzący");
        if (!_cfg.Settings.BlockUpdates)
            AddSystemRow("Windows Update", "svchost.exe, TCP 80,443 (także inne usługi Windows)", "wybrane przy włączaniu");
        if (_cfg.Settings.AllowNtp) AddSystemRow("Synchronizacja czasu", "UDP 123", "z Ustawień");
        if (_cfg.Settings.AllowPing) AddSystemRow("Ping", "ICMP echo", "wychodzący + odpowiedź w LAN");

        foreach (var p in _cfg.Programs)
        {
            var scope = p.Scope switch
            {
                RuleScope.Internet => "Internet i LAN",
                RuleScope.Lan => "Tylko LAN",
                _ => $"Tylko {p.Addresses}",
            };
            if (p.Scope != RuleScope.Internet && p.Ports.Length > 0) scope += $", {Ui.ProtoName(p.Protocol)} {p.Ports}";
            else if (p.Scope != RuleScope.Internet && p.Protocol != RuleProto.Both) scope += $", {Ui.ProtoName(p.Protocol)}";
            if (p.Inbound) scope += ", + przychodzące";
            var item = AddRow("Program", p.Name, p.Path, scope, p, p.Enabled);
            if (InputCheck.ProgramError(p.Path) != null)
            {
                item.ForeColor = Color.Firebrick;
                item.SubItems[2].Text = p.Path + "  (niedozwolony - pomijany)";
            }
            else if (!File.Exists(p.Path))
            {
                item.ForeColor = Color.Firebrick;
                item.SubItems[2].Text = p.Path + "  (plik nie istnieje)";
            }
        }

        foreach (var a in _cfg.Addresses)
        {
            var scope = a.Ports.Length > 0 ? $"{Ui.ProtoName(a.Protocol)} {a.Ports}"
                : a.Protocol == RuleProto.Both ? "wszystkie porty" : $"{Ui.ProtoName(a.Protocol)}, wszystkie porty";
            AddRow("Adres", a.Name, a.Address, scope + (a.Inbound ? ", + przychodzące" : ""), a, a.Enabled);
        }

        foreach (ListViewItem item in _list.Items)
            if (item.Tag != null && ReferenceEquals(item.Tag, selected)) item.Selected = true;
        _list.EndUpdate();
        _filling = false;
        UpdateState();
    }

    private ListViewItem AddSystemRow(string name, string target, string scope)
    {
        var item = AddRow("System", name, target, scope, null, true);
        item.ForeColor = SystemColors.GrayText;
        return item;
    }

    private ListViewItem AddRow(string type, string name, string target, string scope, object? tag, bool isChecked)
    {
        var item = new ListViewItem(new[] { type, name, target, scope }) { Tag = tag, Checked = isChecked };
        _list.Items.Add(item);
        return item;
    }

    private void OnItemCheck(object? sender, ItemCheckEventArgs e)
    {
        if (_filling) return;
        switch (_list.Items[e.Index].Tag)
        {
            case ProgramRule p: p.Enabled = e.NewValue == CheckState.Checked; break;
            case AddressRule a: a.Enabled = e.NewValue == CheckState.Checked; break;
            default: e.NewValue = CheckState.Checked; break; // wiersze systemowe zmienia się w Ustawieniach
        }
        BeginInvoke(UpdateState);
    }

    private void UpdateState()
    {
        var mode = LockdownEngine.Mode;
        var locked = LockdownEngine.IsLocked;
        var unfinished = LockdownEngine.IsUnfinished;
        var updatesOnly = mode == LockMode.UpdatesOnly;
        _status.Text = unfinished ? "Wycofywanie NIEDOKOŃCZONE"
            : updatesOnly ? "Blokada: WYŁĄCZONA, aktualizacje WYŁĄCZONE"
            : locked ? "Blokada: WŁĄCZONA" : "Blokada: WYŁĄCZONA";
        _status.ForeColor = unfinished || updatesOnly ? Color.DarkOrange : locked ? Color.ForestGreen : Color.Firebrick;
        _apply.Text = mode == LockMode.Locked ? "Zastosuj zmiany" : "Włącz blokadę";
        _rollback.Enabled = locked;
        // Przy włączonej blokadzie o aktualizacjach decyduje wybór przy "Zastosuj"
        var restoreUpdates = mode is LockMode.UpdatesOnly or LockMode.RestoringUpdates;
        _updates.Text = restoreUpdates ? "Przywróć aktualizacje" : "Wyłącz tylko aktualizacje";
        _updates.Enabled = restoreUpdates || mode == LockMode.Off;

        var warnings = locked && File.Exists(Paths.WarningsFile) ? File.ReadAllText(Paths.WarningsFile).Trim() : "";
        _warnings.Text = warnings.Length > 0 ? "UWAGA: " + warnings : "";
        _warnings.Visible = warnings.Length > 0;
        _edit.Enabled = _remove.Enabled = SelectedRule != null;

        var programs = _cfg.Programs.Count(p => p.Enabled);
        var addresses = _cfg.Addresses.Count(a => a.Enabled);
        _hint.Text = $"Dozwolone programy: {programs}, adresy: {addresses}." +
                     (Dirty ? (locked ? "  Są niezastosowane zmiany." : "  Lista nie jest zapisana.") : "") +
                     (unfinished ? $"  Wycofanie jest ponawiane co {GuardTask.GuardMinutes} min."
                         : updatesOnly ? $"  Strażnik pilnuje wyłączonych aktualizacji co {GuardTask.GuardMinutes} min."
                         : locked ? $"  Strażnik sprawdza blokadę co {GuardTask.GuardMinutes} min." : "");
    }

    // ---------- edycja listy ----------

    private void OnAddProgram(object? sender, EventArgs e)
    {
        using var dialog = new ProgramRuleDialog(null, "Dodaj program");
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _cfg.Programs.AddRange(dialog.Results);
        RefreshList();
    }

    private void OnAddAddress(object? sender, EventArgs e)
    {
        using var dialog = new AddressRuleDialog(null, "Dodaj adres");
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Result == null) return;
        _cfg.Addresses.Add(dialog.Result);
        RefreshList();
    }

    private void OnEdit(object? sender, EventArgs e)
    {
        switch (SelectedRule)
        {
            case ProgramRule p:
            {
                using var dialog = new ProgramRuleDialog(p.Clone(), "Edytuj program");
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                var index = _cfg.Programs.IndexOf(p);
                _cfg.Programs.RemoveAt(index);
                _cfg.Programs.InsertRange(index, dialog.Results);
                break;
            }
            case AddressRule a:
            {
                using var dialog = new AddressRuleDialog(a.Clone(), "Edytuj adres");
                if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Result == null) return;
                _cfg.Addresses[_cfg.Addresses.IndexOf(a)] = dialog.Result;
                break;
            }
            default: return;
        }
        RefreshList();
    }

    private void OnRemove(object? sender, EventArgs e)
    {
        switch (SelectedRule)
        {
            case ProgramRule p: _cfg.Programs.Remove(p); break;
            case AddressRule a: _cfg.Addresses.Remove(a); break;
            default: return;
        }
        RefreshList();
    }

    private void OnSettings(object? sender, EventArgs e)
    {
        using var dialog = new SettingsDialog(_cfg.Settings);
        var hashBefore = _cfg.Settings.PasswordHash;
        dialog.ShowDialog(this);
        // Hasło zapisało się od razu na dysk - nie może liczyć się jako niezastosowana zmiana
        if (_cfg.Settings.PasswordHash != hashBefore)
        {
            var applied = Config.FromJson(_appliedJson);
            applied.Settings.PasswordHash = _cfg.Settings.PasswordHash;
            _appliedJson = applied.ToJson();
        }
        RefreshList();
    }

    private void OnShowBlocked(object? sender, EventArgs e)
    {
        if (_blocked is { IsDisposed: false }) { _blocked.Activate(); return; }
        _blocked = new BlockedForm(
            p => { _cfg.Programs.Add(p); RefreshList(); },
            a => { _cfg.Addresses.Add(a); RefreshList(); });
        _blocked.Show(this);
    }

    // ---------- eksport i import ----------

    private const string TransferFilter = "Ustawienia IOT-Lockdown (*.json)|*.json";

    private void OnExport(object? sender, EventArgs e)
    {
        var includePassword = _cfg.Settings.PasswordHash != null && Ui.Ask(this,
            "Dołączyć hasło programu (w postaci skrótu) do pliku?\n\nPo imporcie na innym komputerze będzie obowiązywało to samo hasło.");
        using var dialog = new SaveFileDialog { Filter = TransferFilter, FileName = $"iot-lockdown-{Environment.MachineName}.json" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            File.WriteAllText(dialog.FileName, ConfigTransfer.Export(_cfg, includePassword));
            Ui.Info(this, "Zapisano listę widoczną w oknie i ustawienia:\n" + dialog.FileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Ui.Error(this, $"Nie udało się zapisać pliku: {ex.Message}");
        }
    }

    private void OnImport(object? sender, EventArgs e)
    {
        using var open = new OpenFileDialog { Filter = TransferFilter };
        if (open.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var imported = ConfigTransfer.Parse(File.ReadAllText(open.FileName), out var errors);
            if (imported == null)
            {
                Ui.Error(this, "Nie zaimportowano niczego:\n\n" + string.Join("\n", errors.Take(10)));
                return;
            }
            var plan = new ImportPlan(imported, File.Exists);
            using var dialog = new ImportDialog(plan);
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            Replace(plan.Resolve());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Ui.Error(this, $"Nie udało się zaimportować ustawień: {ex.Message}");
        }
    }

    private void Replace(Config imported)
    {
        // Hasło zapisuje się od razu (jak w Ustawieniach); brak hasła w pliku nie zmienia obecnego
        var hash = imported.Settings.PasswordHash;
        if (hash != null)
        {
            LockdownEngine.SavePasswordHash(hash);
            var applied = Config.FromJson(_appliedJson);
            applied.Settings.PasswordHash = hash;
            _appliedJson = applied.ToJson();
        }
        imported.Settings.PasswordHash = hash ?? _cfg.Settings.PasswordHash;

        _cfg.Programs.Clear();
        _cfg.Programs.AddRange(imported.Programs);
        _cfg.Addresses.Clear();
        _cfg.Addresses.AddRange(imported.Addresses);
        _cfg.Settings = imported.Settings;
        RefreshList();
        Ui.Info(this, "Ustawienia wczytane. Zacznie obowiązywać w zaporze po \"Włącz blokadę\" lub \"Zastosuj zmiany\".");
    }

    // ---------- blokada ----------

    private async void OnApply(object? sender, EventArgs e)
    {
        var missing = _cfg.Programs.Where(p => p.Enabled && !File.Exists(p.Path)).Select(p => p.Path).ToList();
        if (missing.Count > 0)
        {
            Ui.Error(this, "Te pliki nie istnieją - popraw ścieżki albo odznacz wpisy:\n\n" + string.Join("\n", missing));
            return;
        }
        var forbidden = _cfg.Programs.Where(p => p.Enabled && InputCheck.ProgramError(p.Path) != null)
            .Select(p => p.Path).ToList();
        if (forbidden.Count > 0 && !Ui.Ask(this, "Te wpisy są niedozwolone i nie dostaną reguł:\n\n" +
                                                 string.Join("\n", forbidden) + "\n\nKontynuować?")) return;
        _net = NetworkInfo.Read();
        if (_net.DnsServers.Count == 0 && !Ui.Ask(this,
                "Nie wykryto serwera DNS na aktywnej karcie sieciowej. Programy nie będą mogły rozwiązywać nazw " +
                "(np. serwerów RustDesk).\n\nKontynuować mimo to?")) return;
        if (!_cfg.Programs.Any(p => p.Enabled && p.Scope == RuleScope.Internet) && !Ui.Ask(this,
                "Na liście nie ma żadnego programu z dostępem do internetu. Po włączeniu blokady zdalny dostęp " +
                "do tego komputera nie będzie możliwy.\n\nKontynuować?")) return;

        // Przy "Zastosuj" zawsze pytamy - to także jedyne miejsce zmiany tego wyboru
        var firstTime = LockdownEngine.Mode == LockMode.Off;
        using (var choice = new UpdateChoiceDialog(_cfg.Settings.BlockUpdates, firstTime))
        {
            if (choice.ShowDialog(this) != DialogResult.OK) return;
            _cfg.Settings.BlockUpdates = choice.BlockUpdates;
        }
        RefreshList();

        var log = new List<string>();
        var engine = new LockdownEngine(log.Add);
        var cfg = Config.FromJson(_cfg.ToJson());
        SetBusy(true);
        try
        {
            try
            {
                await Task.Run(() => engine.Apply(cfg, withPending: true));
            }
            catch (Exception ex)
            {
                var reverted = "Poprzedni stan został przywrócony.";
                var retry = $"Próba będzie ponawiana automatycznie co {GuardTask.RevertRetryMinutes} min.";
                try
                {
                    if (await Task.Run(engine.RevertPending) > 0) reverted = $"Przywracanie zakończyło się błędami. {retry}";
                }
                catch (Exception revertEx) { reverted = $"Przywracanie poprzedniego stanu nie powiodło się: {revertEx.Message}\n{retry}"; }
                Ui.Error(this, $"Nie udało się zastosować blokady:\n{ex.Message}\n\n{reverted}");
                return;
            }

            DialogResult answer;
            using (var dialog = new ConfirmCountdownDialog(_net.DnsServers.Count > 0))
                answer = dialog.ShowDialog(this);

            if (answer == DialogResult.OK)
            {
                if (!await Task.Run(engine.Confirm))
                    Ui.Error(this, "Zmiany NIE zostały zachowane - czas na potwierdzenie minął i trwa lub zakończył się powrót " +
                                   "do poprzedniego stanu. Sprawdź status blokady i w razie potrzeby zastosuj ponownie.");
            }
            else
            {
                var errors = await Task.Run(engine.RevertPending);
                if (errors > 0) Ui.Error(this, "Powrót zakończył się błędami:\n\n" + string.Join("\n", log.TakeLast(15)));
                else Ui.Info(this, "Zmiany nie zostały potwierdzone - przywrócono poprzedni stan.");
            }
        }
        catch (Exception ex)
        {
            Ui.Error(this, ex.Message + (LockdownEngine.IsPending
                ? $"\n\nPowrót do poprzedniego stanu będzie ponawiany co {GuardTask.RevertRetryMinutes} min." : ""));
        }
        finally
        {
            ReloadBaseline();
            SetBusy(false);
        }
    }

    private async void OnRollback(object? sender, EventArgs e)
    {
        bool keepBlocked;
        using (var dialog = new RollbackDialog())
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            keepBlocked = dialog.KeepUpdatesBlocked;
        }
        await RunOperation(engine => engine.Rollback(keepBlocked), keepBlocked
            ? "Zapora przywrócona. Aktualizacje pozostają wyłączone. Uruchom ponownie komputer."
            : "Blokada została w pełni wycofana. Uruchom ponownie komputer.");
    }

    private async void OnUpdates(object? sender, EventArgs e)
    {
        if (LockdownEngine.Mode == LockMode.Off)
        {
            if (!Ui.Ask(this, "Wyłączyć Windows Update bez włączania blokady?\n\nZapora i sieć pozostaną bez zmian, " +
                              "a strażnik będzie pilnował, żeby aktualizacje nie wróciły.")) return;
            await RunOperation(engine => { engine.DisableUpdatesOnly(); return 0; },
                "Aktualizacje wyłączone. Przywrócisz je przyciskiem \"Przywróć aktualizacje\".");
        }
        else
        {
            if (!Ui.Ask(this, "Przywrócić ustawienia Windows Update sprzed wyłączenia?\n\nSystem znów będzie mógł się aktualizować.")) return;
            await RunOperation(engine => engine.Rollback(keepUpdatesBlocked: false),
                "Ustawienia Windows Update przywrócone. Uruchom ponownie komputer.");
        }
    }

    /// <summary>Wykonuje operację w tle i pokazuje wynik; operacja zwraca liczbę błędów.</summary>
    private async Task RunOperation(Func<LockdownEngine, int> operation, string success)
    {
        var log = new List<string>();
        var engine = new LockdownEngine(log.Add);
        SetBusy(true);
        try
        {
            var errors = await Task.Run(() => operation(engine));
            if (errors > 0)
                Ui.Error(this, $"Operacja zakończyła się błędami ({errors}). Kopie stanu zostały zachowane, " +
                               $"a program ponowi próbę za maks. {GuardTask.GuardMinutes} min.\n\n" +
                               string.Join("\n", log.TakeLast(15)));
            else Ui.Info(this, success);
        }
        catch (Exception ex)
        {
            Ui.Error(this, ex.Message);
        }
        finally
        {
            ReloadBaseline();
            SetBusy(false);
        }
    }

    /// <summary>Po każdej operacji punktem odniesienia jest to, co faktycznie leży na dysku.</summary>
    private void ReloadBaseline()
    {
        try { _appliedJson = Config.Load(Paths.ConfigFile).ToJson(); }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException) { }
    }

    private void SetBusy(bool busy)
    {
        Enabled = !busy;
        UseWaitCursor = busy;
        if (!busy) RefreshList();
    }

    private void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (!Dirty) return;
        if (LockdownEngine.IsLocked)
        {
            e.Cancel = !Ui.Ask(this, "Są niezastosowane zmiany - zostaną utracone. Zamknąć program?");
            return;
        }
        var answer = MessageBox.Show(this, "Zapisać listę dozwolonych na później?", Ui.AppName,
            MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        if (answer == DialogResult.Cancel) { e.Cancel = true; return; }
        if (answer != DialogResult.Yes) return;
        try
        {
            Directory.CreateDirectory(Paths.InstallDir);
            _cfg.Save(Paths.ConfigFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Ui.Error(this, $"Nie udało się zapisać listy: {ex.Message}");
            e.Cancel = true;
        }
    }
}
