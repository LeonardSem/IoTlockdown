using System.Runtime.InteropServices;
using System.Text;
using IotLockdown.Core;
using IotLockdown.Model;
using IotLockdown.UI;

namespace IotLockdown;

internal static class Program
{
    /// <summary>
    /// Bez argumentów: okno. --guard: strażnik (zadanie harmonogramu). --revert-pending: powrót po braku potwierdzenia.
    /// --dry-run [--config plik]: wypisuje reguły, które zostałyby utworzone, niczego nie zmieniając.
    /// </summary>
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args.Contains("--guard")) { new LockdownEngine().Guard(); return 0; }
            if (args.Contains("--revert-pending")) return new LockdownEngine().RevertIfDue();
            if (args.Contains("--dry-run")) return DryRun(args);
        }
        catch (Exception ex)
        {
            LockdownEngine.Log($"BŁĄD ({string.Join(' ', args)}): {ex}");
            return 1;
        }

        ApplicationConfiguration.Initialize();
        Config cfg;
        try
        {
            cfg = Config.Load(Paths.ConfigFile);
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException)
        {
            var backup = Config.LoadWithFallback(Paths.LastGoodConfigFile, Paths.PrevConfigFile, out _);
            Ui.Error(null, $"Nie można odczytać konfiguracji {Paths.ConfigFile}:\n{ex.Message}\n\n" +
                           (backup != null ? "Wczytano ostatnią dobrą kopię listy." : "Program startuje z pustą listą."));
            cfg = backup ?? new Config();
        }

        if (cfg.Settings.PasswordHash != null && !AskPassword(cfg.Settings.PasswordHash)) return 1;
        Application.Run(new MainForm(cfg));
        return 0;
    }

    private static bool AskPassword(string hash)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var dialog = new PasswordDialog(setting: false);
            if (dialog.ShowDialog() != DialogResult.OK) return false;
            if (Password.Verify(dialog.Password, hash)) return true;
            Ui.Error(null, "Nieprawidłowe hasło.");
        }
        return false;
    }

    private static int DryRun(string[] args)
    {
        if (!Console.IsOutputRedirected) AttachConsole(-1);
        try { Console.OutputEncoding = Encoding.UTF8; } catch (IOException) { }

        var index = Array.IndexOf(args, "--config");
        var path = index >= 0 && index + 1 < args.Length ? args[index + 1] : Paths.ConfigFile;
        var cfg = Config.Load(path);
        var net = NetworkInfo.Read();
        var (total, enabled, ours) = new FirewallService().Count();

        Console.WriteLine();
        Console.WriteLine($"Konfiguracja: {path}{(File.Exists(path) ? "" : " (brak pliku - pusta lista)")}");
        Console.WriteLine($"Blokada założona: {(LockdownEngine.IsLocked ? "tak" : "nie")}");
        Console.WriteLine($"Serwery DNS: {(net.DnsServers.Count > 0 ? string.Join(", ", net.DnsServers) : "(nie wykryto)")}, DHCP: {(net.Dhcp ? "tak" : "nie")}");
        Console.WriteLine($"Zapora teraz: reguł {total}, włączonych {enabled}, w grupie {FirewallService.Group}: {ours}");
        Console.WriteLine("Reguły, które zostałyby utworzone (wszystko inne zablokowane):");
        foreach (var rule in RuleBuilder.Build(cfg, net)) Console.WriteLine("  " + rule);
        return 0;
    }

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);
}
