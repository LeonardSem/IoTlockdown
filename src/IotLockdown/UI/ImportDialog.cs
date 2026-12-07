using IotLockdown.Core;
using IotLockdown.Model;

namespace IotLockdown.UI;

/// <summary>Podgląd importu i decyzje o programach, których nie ma na tym komputerze.</summary>
internal sealed class ImportDialog : Form
{
    private readonly ImportPlan _plan;
    private readonly ListView _list = new()
    {
        View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false,
        Size = new Size(720, 200),
    };
    private readonly Button _ok;

    public ImportDialog(ImportPlan plan)
    {
        _plan = plan;
        var cfg = plan.Config;
        _ok = Ui.Btn("Importuj", (_, _) => DialogResult = DialogResult.OK);

        var summary = $"Programy: {cfg.Programs.Count}, adresy: {cfg.Addresses.Count}.\n" +
                      $"Windows Update: {(cfg.Settings.BlockUpdates ? "wyłączone" : "włączone")}, " +
                      $"ping: {(cfg.Settings.AllowPing ? "tak" : "nie")}, NTP: {(cfg.Settings.AllowNtp ? "tak" : "nie")}.\n" +
                      "Obecna lista zostanie zastąpiona. W zaporze nic się nie zmieni przed \"Zastosuj\"." +
                      (cfg.Settings.PasswordHash != null
                          ? "\nPlik zawiera hasło - od razu zastąpi hasło programu na tym komputerze."
                          : "");
        var rows = new List<(string, Control)> { ("", Ui.Text(summary)) };

        var web = cfg.Addresses.Where(a => a.Enabled && InputCheck.OpensWebToInternet(a.Address, a.Ports, a.Protocol))
            .Select(a => a.Name).ToList();
        if (web.Count > 0)
            rows.Add(("", Warning("Reguły otwierające 80/443 do internetu wszystkim programom: " + string.Join(", ", web))));

        if (plan.Missing.Count > 0)
        {
            rows.Add(("", Warning($"UWAGA: {plan.Missing.Count} programów nie ma pod zapisaną ścieżką.\n" +
                                  "Dla każdego wskaż plik albo wybierz Ignoruj (wpis nie zostanie zaimportowany).")));
            _list.Columns.Add("Nazwa", 150);
            _list.Columns.Add("Ścieżka", 440);
            _list.Columns.Add("Decyzja", 110);
            foreach (var missing in plan.Missing)
                _list.Items.Add(new ListViewItem(new[] { missing.Rule.Name, missing.Rule.Path, "" }) { Tag = missing });
            _list.Items[0].Selected = true;
            rows.Add(("", Ui.Column(_list, Ui.Row(Ui.Btn("Wskaż...", OnPoint), Ui.Btn("Ignoruj", OnIgnore)))));
        }

        Ui.BuildDialog(this, "Import ustawień", _ok, rows.ToArray());
        UpdateRows();
    }

    private static Label Warning(string text)
    {
        var label = Ui.Text(text);
        label.ForeColor = Color.Firebrick;
        return label;
    }

    private ListViewItem? Selected => _list.SelectedItems.Count > 0 ? _list.SelectedItems[0] : null;

    private void OnPoint(object? sender, EventArgs e)
    {
        if (Selected?.Tag is not MissingProgram missing) { Ui.Info(this, "Zaznacz wiersz na liście."); return; }
        using var dialog = new OpenFileDialog
        {
            Title = $"Wskaż program: {missing.Rule.Name}",
            Filter = "Programy (*.exe)|*.exe",
            FileName = Path.GetFileName(missing.Rule.Path),
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        if (InputCheck.ProgramError(dialog.FileName) is { } error) { Ui.Error(this, error); return; }
        missing.NewPath = dialog.FileName;
        missing.Ignore = false;
        UpdateRows();
    }

    private void OnIgnore(object? sender, EventArgs e)
    {
        if (Selected?.Tag is not MissingProgram missing) { Ui.Info(this, "Zaznacz wiersz na liście."); return; }
        missing.Ignore = true;
        missing.NewPath = null;
        UpdateRows();
    }

    private void UpdateRows()
    {
        foreach (ListViewItem item in _list.Items)
        {
            var missing = (MissingProgram)item.Tag!;
            item.SubItems[1].Text = missing.NewPath ?? missing.Rule.Path;
            item.SubItems[2].Text = missing.Ignore ? "ignoruj" : missing.NewPath != null ? "poprawiona" : "do decyzji";
        }
        _ok.Enabled = _plan.Ready;
    }
}
