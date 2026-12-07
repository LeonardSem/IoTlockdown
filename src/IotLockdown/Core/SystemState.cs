using System.Text.Json;
using System.Text.Json.Nodes;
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
        ExportFirewall();

        var (registry, services) = BackupUpdates();

        var state = new
        {
            Created = DateTime.Now.ToString("s"), Registry = registry, Services = services,
            IPv6Enabled = ReadIPv6(), FwLogPaths = ReadLogPaths(log),
        };
        Files.WriteAtomic(Paths.StateFile, JsonSerializer.Serialize(state, Indented));
        log($"Stan początkowy zapisany w {Paths.InstallDir}");
    }

    /// <summary>Kopia samych ustawień aktualizacji - gdy wyłączamy je bez zakładania blokady.</summary>
    public static void SaveUpdatesOnly(Action<string> log)
    {
        var (registry, services) = BackupUpdates();
        var state = new { Created = DateTime.Now.ToString("s"), Registry = registry, Services = services };
        Files.WriteAtomic(Paths.StateFile, JsonSerializer.Serialize(state, Indented));
        log($"Ustawienia aktualizacji zapisane w {Paths.InstallDir}");
    }

    private static (Dictionary<string, bool> Registry, Dictionary<string, int> Services) BackupUpdates()
    {
        var registry = new Dictionary<string, bool>();
        foreach (var key in PolicyKeys)
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(SubKey(key));
            registry[key] = k != null;
            if (k == null) continue;
            var file = RegBackupPath(key);
            var (code, output) = Native.Run("reg.exe", $"export \"{key}\" \"{file}\" /y");
            if (code != 0 || !File.Exists(file))
                throw new InvalidOperationException($"Nie udało się wyeksportować {key} (kod {code}): {output.Trim()}");
        }

        var services = new Dictionary<string, int>();
        foreach (var s in WuServices)
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(ServiceKey(s));
            if (k?.GetValue("Start") is int start) services[s] = start;
        }
        return (registry, services);
    }

    /// <summary>
    /// Ponowne włączenie blokady, gdy aktualizacje zostały wyłączone po wycofaniu: świeża kopia zapory i IPv6,
    /// a oryginalne ustawienia aktualizacji w state.json pozostają nietknięte.
    /// </summary>
    public static void RefreshNetwork(Action<string> log)
    {
        ExportFirewall();
        var state = JsonNode.Parse(File.ReadAllText(Paths.StateFile))!.AsObject();
        state["IPv6Enabled"] = JsonSerializer.SerializeToNode(ReadIPv6());
        state["FwLogPaths"] = JsonSerializer.SerializeToNode(ReadLogPaths(log));
        Files.WriteAtomic(Paths.StateFile, state.ToJsonString(Indented));
        log("Zapisano bieżący stan zapory i IPv6");
    }

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private static void ExportFirewall()
    {
        File.Delete(Paths.FwBackup);
        var (code, output) = Native.Run("netsh.exe", $"advfirewall export \"{Paths.FwBackup}\"");
        if (code != 0 || !File.Exists(Paths.FwBackup))
            throw new InvalidOperationException($"Nie udało się wykonać kopii zapory (kod {code}): {output.Trim()}");
    }

    private static string[] ReadIPv6()
    {
        var (code, output) = Native.PowerShell(
            "Get-NetAdapterBinding -ComponentID ms_tcpip6 | Where-Object Enabled | ForEach-Object Name");
        if (code != 0) throw new InvalidOperationException($"Nie udało się odczytać stanu IPv6: {output.Trim()}");
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    /// <summary>Import kopii zapory zmienia typ tej wartości z REG_EXPAND_SZ na REG_SZ, więc pamiętamy ją osobno.</summary>
    private static Dictionary<string, RegText> ReadLogPaths(Action<string> log)
    {
        var logPaths = new Dictionary<string, RegText>();
        foreach (var profile in FwProfiles)
        {
            using var k = Registry.LocalMachine.OpenSubKey(FwLogKey(profile));
            if (k?.GetValue("LogFilePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string value)
                logPaths[profile] = new RegText(value, k.GetValueKind("LogFilePath").ToString());
        }
        log("Dziennik zapory - zapamiętane typy LogFilePath: " +
            (logPaths.Count == 0 ? "brak danych" : string.Join(", ", logPaths.Select(p => $"{p.Key}={p.Value.Kind}"))));
        return logPaths;
    }

    private static JsonDocument ReadState() => JsonDocument.Parse(File.ReadAllText(Paths.StateFile));

    /// <summary>Usuwa kopie stanu - dopiero gdy nie ma już czego przywracać.</summary>
    public static void DeleteBackups()
    {
        File.Delete(Paths.StateFile);
        File.Delete(Paths.FwBackup);
        foreach (var key in PolicyKeys) File.Delete(RegBackupPath(key));
    }

    /// <summary>Przywraca zaporę i IPv6; zwraca liczbę błędów.</summary>
    public static int RestoreNetwork(Action<string> log)
    {
        using var doc = ReadState();
        var root = doc.RootElement;
        var errors = 0;

        var (code, output) = Native.Run("netsh.exe", $"advfirewall import \"{Paths.FwBackup}\"");
        if (code == 0) log("Zapora przywrócona z kopii");
        else { log($"BŁĄD: import zapory (kod {code}): {output.Trim()}"); errors++; }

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
        var missing = MissingAdapters(saved, present);
        foreach (var name in missing)
            log($"Ostrzeżenie: brak karty '{name}' - IPv6 na niej nie zostało przywrócone");

        foreach (var name in saved.Except(missing))
        {
            var (c, o) = Native.PowerShell($"Enable-NetAdapterBinding -Name '{name.Replace("'", "''")}' -ComponentID ms_tcpip6");
            if (c != 0) { log($"BŁĄD: IPv6 na '{name}': {o.Trim()}"); errors++; }
        }
        log("IPv6 przywrócone");
        // Na końcu, żeby żaden wcześniejszy krok nie nadpisał przywróconej wartości
        RestoreLogPaths(root, log);
        return errors;
    }

    /// <summary>Przywraca zasady i usługi aktualizacji sprzed blokady; zwraca liczbę błędów.</summary>
    public static int RestoreUpdates(Action<string> log)
    {
        using var doc = ReadState();
        var root = doc.RootElement;
        var errors = 0;

        if (root.TryGetProperty("Registry", out var reg))
            foreach (var p in reg.EnumerateObject())
            {
                try
                {
                    Registry.LocalMachine.DeleteSubKeyTree(SubKey(p.Name), false);
                    if (p.Value.ValueKind == JsonValueKind.True)
                    {
                        var (code, _) = Native.Run("reg.exe", $"import \"{RegBackupPath(p.Name)}\"");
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

    /// <summary>Wyłącza IPv6 tam, gdzie jest włączone (także na nowych kartach).</summary>
    public static void DisableIPv6(Action<string> log)
    {
        var (code, output) = Native.PowerShell(
            "Get-NetAdapterBinding -ComponentID ms_tcpip6 | Where-Object Enabled | " +
            "ForEach-Object { Disable-NetAdapterBinding -Name $_.Name -ComponentID ms_tcpip6; $_.Name }");
        if (code != 0)
        {
            log($"Ostrzeżenie: nie udało się wyłączyć IPv6: {output.Trim()}");
            return;
        }
        var names = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (names.Length > 0) log($"IPv6 wyłączone: {string.Join(", ", names)}");
    }

    public sealed record PolicyValue(string Key, string Name, object Value);

    private const string Policies = @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\";
    private const string Wu = Policies + @"Windows\WindowsUpdate";

    /// <summary>Zasady Windows Update - te same wartości co w lockdown.ps1 (odpowiedniki gpedit.msc).</summary>
    public static readonly PolicyValue[] UpdatePolicies =
    {
        new(Wu, "DoNotConnectToWindowsUpdateInternetLocations", 1),
        new(Wu, "SetDisableUXWUAccess", 1),
        new(Wu, "ExcludeWUDriversInQualityUpdate", 1),
        new(Wu, "WUServer", "http://127.0.0.1"),
        new(Wu, "WUStatusServer", "http://127.0.0.1"),
        new(Wu + @"\AU", "NoAutoUpdate", 1),
        new(Wu + @"\AU", "UseWUServer", 1),
        new(Wu + @"\AU", "NoAutoRebootWithLoggedOnUsers", 1),
        new(Policies + @"Windows\DeliveryOptimization", "DODownloadMode", 99),
        new(Policies + "WindowsStore", "AutoDownload", 2),
    };

    /// <summary>Ustawia brakujące lub zmienione zasady; loguje tylko faktyczne zmiany.</summary>
    public static void BlockWindowsUpdate(Action<string> log)
    {
        var changed = 0;
        foreach (var p in UpdatePolicies)
        {
            if (p.Value.Equals(Registry.GetValue(p.Key, p.Name, null))) continue;
            Registry.SetValue(p.Key, p.Name, p.Value,
                p.Value is int ? RegistryValueKind.DWord : RegistryValueKind.String);
            changed++;
        }
        if (changed > 0) log($"Zasady Windows Update ustawione (zmienione wartości: {changed})");
    }

    /// <summary>Zatrzymuje i wyłącza usługi aktualizacji. Usługi chronione przez system są pomijane.</summary>
    public static void DisableUpdateServices(IEnumerable<string> services, Action<string>? log = null)
    {
        foreach (var s in services)
        {
            try
            {
                using var k = Registry.LocalMachine.OpenSubKey(ServiceKey(s));
                if (k == null) continue;
                if (k.GetValue("Start") is not int start || start != 4)
                {
                    using var writable = Registry.LocalMachine.OpenSubKey(ServiceKey(s), true)!;
                    writable.SetValue("Start", 4, RegistryValueKind.DWord);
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
