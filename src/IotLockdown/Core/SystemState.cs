using System.Text.Json;
using Microsoft.Win32;

namespace IotLockdown.Core;

/// <summary>
/// Stan sprzed blokady: kopia zapory, klucze zasad, typy uruchomienia usług, IPv6.
/// Nazwy plików i format state.json są takie same jak w lockdown.ps1, więc blokada
/// założona skryptem jest przejmowana, a wycofanie wraca do prawdziwego oryginału.
/// </summary>
public static class SystemState
{
    public static readonly string[] WuServices = { "wuauserv", "UsoSvc", "DoSvc", "WaaSMedicSvc" };

    public static readonly string[] PolicyKeys =
    {
        @"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate",
        @"HKLM\SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization",
        @"HKLM\SOFTWARE\Policies\Microsoft\WindowsStore",
    };

    private static string SubKey(string key) => key[@"HKLM\".Length..];

    private static string RegBackupPath(string key) =>
        Path.Combine(Paths.InstallDir, key.Replace('\\', '_').Replace(':', '_') + ".reg");

    private static readonly string[] FwProfiles = { "DomainProfile", "StandardProfile", "PublicProfile" };

    private static string FwLogKey(string profile) =>
        $@"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\{profile}\Logging";

    private sealed record RegText(string Value, string Kind);

    private static string ServiceKey(string name) => $@"SYSTEM\CurrentControlSet\Services\{name}";

    /// <summary>Zapisuje stan początkowy. Rzuca wyjątek, zanim cokolwiek w systemie zostanie zmienione.</summary>
    public static void Save(Action<string> log)
    {
        File.Delete(Paths.FwBackup);
        var (code, output) = Native.Run("netsh.exe", $"advfirewall export \"{Paths.FwBackup}\"");
        if (code != 0 || !File.Exists(Paths.FwBackup))
            throw new InvalidOperationException($"Nie udało się wykonać kopii zapory (kod {code}): {output.Trim()}");

        var registry = new Dictionary<string, bool>();
        foreach (var key in PolicyKeys)
        {
            using var k = Registry.LocalMachine.OpenSubKey(SubKey(key));
            registry[key] = k != null;
            if (k == null) continue;
            var file = RegBackupPath(key);
            (code, output) = Native.Run("reg.exe", $"export \"{key}\" \"{file}\" /y");
            if (code != 0 || !File.Exists(file))
                throw new InvalidOperationException($"Nie udało się wyeksportować {key} (kod {code}): {output.Trim()}");
        }

        var services = new Dictionary<string, int>();
        foreach (var s in WuServices)
        {
            using var k = Registry.LocalMachine.OpenSubKey(ServiceKey(s));
            if (k?.GetValue("Start") is int start) services[s] = start;
        }

        var (psCode, psOut) = Native.PowerShell(
            "Get-NetAdapterBinding -ComponentID ms_tcpip6 | Where-Object Enabled | ForEach-Object Name");
        if (psCode != 0) throw new InvalidOperationException($"Nie udało się odczytać stanu IPv6: {psOut.Trim()}");
        var ipv6 = psOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        // Import kopii zapory zmienia typ tej wartości z REG_EXPAND_SZ na REG_SZ, więc pamiętamy ją osobno
        var logPaths = new Dictionary<string, RegText>();
        foreach (var profile in FwProfiles)
        {
            using var k = Registry.LocalMachine.OpenSubKey(FwLogKey(profile));
            if (k?.GetValue("LogFilePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string value)
                logPaths[profile] = new RegText(value, k.GetValueKind("LogFilePath").ToString());
        }

        log("Dziennik zapory - zapamiętane typy LogFilePath: " +
            (logPaths.Count == 0 ? "brak danych" : string.Join(", ", logPaths.Select(p => $"{p.Key}={p.Value.Kind}"))));

        var state = new
        {
            Created = DateTime.Now.ToString("s"), Registry = registry, Services = services,
            IPv6Enabled = ipv6, FwLogPaths = logPaths,
        };
        Files.WriteAtomic(Paths.StateFile, JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true }));
        log($"Stan początkowy zapisany w {Paths.InstallDir}");
    }

    /// <summary>Przywraca stan początkowy; zwraca liczbę błędów. Przy 0 błędów usuwa pliki kopii.</summary>
    public static int Restore(Action<string> log)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Paths.StateFile));
        var root = doc.RootElement;
        var errors = 0;

        var (code, output) = Native.Run("netsh.exe", $"advfirewall import \"{Paths.FwBackup}\"");
        if (code == 0) log("Zapora przywrócona z kopii");
        else { log($"BŁĄD: import zapory (kod {code}): {output.Trim()}"); errors++; }

        if (root.TryGetProperty("Registry", out var reg))
            foreach (var p in reg.EnumerateObject())
            {
                try
                {
                    Registry.LocalMachine.DeleteSubKeyTree(SubKey(p.Name), false);
                    if (p.Value.ValueKind == JsonValueKind.True)
                    {
                        (code, output) = Native.Run("reg.exe", $"import \"{RegBackupPath(p.Name)}\"");
                        if (code != 0) throw new InvalidOperationException($"reg import zwrócił kod {code}");
                    }
                    log($"Rejestr przywrócony: {p.Name}");
                }
                catch (Exception ex) { log($"BŁĄD: {p.Name}: {ex.Message}"); errors++; }
            }

        if (root.TryGetProperty("Services", out var svc))
            foreach (var p in svc.EnumerateObject())
            {
                try
                {
                    using var k = Registry.LocalMachine.OpenSubKey(ServiceKey(p.Name))
                                  ?? throw new InvalidOperationException("brak klucza usługi");
                    var want = p.Value.GetInt32();
                    // Do zapisu otwieramy tylko przy różnicy - klucze usług chronionych mogą na to nie pozwalać
                    if (k.GetValue("Start") is not int now || now != want)
                    {
                        using var writable = Registry.LocalMachine.OpenSubKey(ServiceKey(p.Name), true)!;
                        writable.SetValue("Start", want, RegistryValueKind.DWord);
                    }
                    log($"Usługa {p.Name}: Start={want}");
                }
                catch (Exception ex) { log($"BŁĄD: usługa {p.Name}: {ex.Message}"); errors++; }
            }

        // PowerShell 5.1 zapisuje jednoelementową listę jako tablicę, ale dopuszczamy też sam tekst
        var names = new List<string>();
        if (root.TryGetProperty("IPv6Enabled", out var v6))
        {
            if (v6.ValueKind == JsonValueKind.Array) names.AddRange(v6.EnumerateArray().Select(e => e.GetString() ?? ""));
            else if (v6.ValueKind == JsonValueKind.String) names.Add(v6.GetString() ?? "");
        }
        // Wersja 1.0.0 zapisywała w tej liście także komunikaty CLIXML PowerShella - to nie są nazwy kart
        var saved = names.Where(n => n.Length > 0 && !n.StartsWith("#<") && !n.StartsWith("<Objs")).ToList();

        var (listCode, listOut) = Native.PowerShell("Get-NetAdapterBinding -ComponentID ms_tcpip6 | ForEach-Object Name");
        // Gdy listy kart nie da się odczytać, próbujemy wszystkich zapisanych
        var present = listCode == 0
            ? listOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : saved.ToArray();
        foreach (var name in MissingAdapters(saved, present))
            log($"Ostrzeżenie: brak karty '{name}' - IPv6 na niej nie zostało przywrócone");

        foreach (var name in saved.Except(MissingAdapters(saved, present)))
        {
            var (c, o) = Native.PowerShell($"Enable-NetAdapterBinding -Name '{name.Replace("'", "''")}' -ComponentID ms_tcpip6");
            if (c != 0) { log($"BŁĄD: IPv6 na '{name}': {o.Trim()}"); errors++; }
        }
        log("IPv6 przywrócone");
        // Na końcu, żeby żaden wcześniejszy krok nie nadpisał przywróconej wartości
        RestoreLogPaths(root, log);

        if (errors == 0)
        {
            File.Delete(Paths.StateFile);
            File.Delete(Paths.FwBackup);
            foreach (var key in PolicyKeys) File.Delete(RegBackupPath(key));
        }
        return errors;
    }

    /// <summary>Karty z kopii stanu, których już nie ma (usunięte lub przemianowane).</summary>
    public static List<string> MissingAdapters(IEnumerable<string> saved, IEnumerable<string> present)
    {
        var set = new HashSet<string>(present, StringComparer.OrdinalIgnoreCase);
        return saved.Where(n => !set.Contains(n)).ToList();
    }

    /// <summary>Przywraca typ i treść ścieżki dziennika zapory. Niepowodzenie nie blokuje wycofania.</summary>
    private static void RestoreLogPaths(JsonElement root, Action<string> log)
    {
        // Blokada założona wcześniejszą wersją nie ma tych danych
        if (!root.TryGetProperty("FwLogPaths", out var paths))
        {
            log("Dziennik zapory: kopia stanu nie zawiera LogFilePath");
            return;
        }
        foreach (var p in paths.EnumerateObject())
        {
            try
            {
                var value = p.Value.GetProperty("Value").GetString()!;
                var kind = Enum.Parse<RegistryValueKind>(p.Value.GetProperty("Kind").GetString()!);
                using var k = Registry.LocalMachine.OpenSubKey(FwLogKey(p.Name), true);
                if (k == null)
                {
                    log($"Ostrzeżenie: dziennik zapory ({p.Name}): brak klucza rejestru");
                    continue;
                }
                k.SetValue("LogFilePath", value, kind);
                log($"Dziennik zapory ({p.Name}): zapisano {kind}, odczyt po zapisie: {k.GetValueKind("LogFilePath")}");
            }
            catch (Exception ex) { log($"Ostrzeżenie: ścieżka dziennika zapory ({p.Name}): {ex.Message}"); }
        }
    }

    public static void DisableIPv6(Action<string> log)
    {
        var (code, output) = Native.PowerShell(
            "Get-NetAdapterBinding -ComponentID ms_tcpip6 | Where-Object Enabled | " +
            "ForEach-Object { Disable-NetAdapterBinding -Name $_.Name -ComponentID ms_tcpip6 }");
        log(code == 0 ? "IPv6 wyłączone" : $"Ostrzeżenie: nie udało się wyłączyć IPv6: {output.Trim()}");
    }

    /// <summary>Zasady Windows Update - te same wartości co w lockdown.ps1 (odpowiedniki gpedit.msc).</summary>
    public static void BlockWindowsUpdate(Action<string> log)
    {
        const string wu = @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate";
        Registry.SetValue(wu, "DoNotConnectToWindowsUpdateInternetLocations", 1, RegistryValueKind.DWord);
        Registry.SetValue(wu, "SetDisableUXWUAccess", 1, RegistryValueKind.DWord);
        Registry.SetValue(wu, "ExcludeWUDriversInQualityUpdate", 1, RegistryValueKind.DWord);
        Registry.SetValue(wu, "WUServer", "http://127.0.0.1", RegistryValueKind.String);
        Registry.SetValue(wu, "WUStatusServer", "http://127.0.0.1", RegistryValueKind.String);
        Registry.SetValue(wu + @"\AU", "NoAutoUpdate", 1, RegistryValueKind.DWord);
        Registry.SetValue(wu + @"\AU", "UseWUServer", 1, RegistryValueKind.DWord);
        Registry.SetValue(wu + @"\AU", "NoAutoRebootWithLoggedOnUsers", 1, RegistryValueKind.DWord);
        Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization",
            "DODownloadMode", 99, RegistryValueKind.DWord);
        Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\WindowsStore",
            "AutoDownload", 2, RegistryValueKind.DWord);
        log("Zasady Windows Update ustawione");
    }

    /// <summary>Zatrzymuje i wyłącza usługi aktualizacji. Usługi chronione przez system są pomijane.</summary>
    public static void DisableUpdateServices(IEnumerable<string> services, Action<string>? log = null)
    {
        foreach (var s in services)
        {
            try
            {
                using var k = Registry.LocalMachine.OpenSubKey(ServiceKey(s), true);
                if (k == null) continue;
                if (k.GetValue("Start") is not int start || start != 4)
                {
                    k.SetValue("Start", 4, RegistryValueKind.DWord);
                    log?.Invoke($"Usługa {s}: wyłączona");
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
            {
                log?.Invoke($"Usługa {s}: chroniona przez system - i tak nie ma dostępu do sieci");
            }
            Native.Run("sc.exe", $"stop {s}");
        }
    }
}
