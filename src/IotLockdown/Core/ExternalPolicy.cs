namespace IotLockdown.Core;

/// <summary>
/// Wykrywa to, co osłabia blokadę, a czego program nie zmienia: zasady grupy i zapory innych firm.
/// </summary>
public static class ExternalPolicy
{
    private const string ProfileScript =
        "Get-NetFirewallProfile -PolicyStore ActiveStore | ForEach-Object " +
        "{ 'PROFILE|' + $_.Name + '|' + $_.Enabled + '|' + $_.DefaultInboundAction + '|' + $_.DefaultOutboundAction }";

    private const string Script =
        ProfileScript + "; " +
        "Get-NetFirewallRule -PolicyStore ActiveStore | Where-Object " +
        "{ $_.PolicyStoreSourceType -eq 'GroupPolicy' -and $_.Enabled -eq 'True' -and $_.Action -eq 'Allow' } | " +
        "ForEach-Object { 'GPO|' + $_.DisplayName }; " +
        // Przestrzeni SecurityCenter2 nie ma w Windows Server
        "try { Get-CimInstance -Namespace root/SecurityCenter2 -ClassName FirewallProduct | " +
        "ForEach-Object { 'FIREWALL|' + $_.displayName } } catch { }";

    public static List<string> Check()
    {
        var (code, output) = Native.PowerShell(Script);
        return code == 0
            ? Parse(output)
            : new List<string> { $"nie udało się sprawdzić zasad grupy i innych zapór: {output.Trim()}" };
    }

    /// <summary>Profile, które w tej chwili nie blokują. Pusta lista także wtedy, gdy odczyt się nie udał.</summary>
    public static List<(string Name, string State)> ReadWeakProfiles()
    {
        var (code, output) = Native.PowerShell(ProfileScript);
        return code == 0 ? WeakProfiles(output) : new List<(string, string)>();
    }

    public static List<(string Name, string State)> WeakProfiles(string output) =>
        output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split('|'))
            .Where(p => p.Length == 5 && p[0] == "PROFILE" && (p[2] != "True" || p[3] != "Block" || p[4] != "Block"))
            .Select(p => (p[1], $"włączony: {p[2]}, przychodzące: {p[3]}, wychodzące: {p[4]}"))
            .ToList();

    /// <summary>Początek ostrzeżenia o profilu - po nim strażnik rozpoznaje przypadki, których nie umie naprawić.</summary>
    public static string ProfileWarningPrefix(string name) => $"profil zapory {name} faktycznie nie blokuje";

    public static List<string> Parse(string output)
    {
        var warnings = WeakProfiles(output)
            .Select(p => $"{ProfileWarningPrefix(p.Name)} ({p.State}) - sprawdź zasady grupy")
            .ToList();
        var groupRules = new List<string>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split('|');
            switch (parts[0])
            {
                case "GPO" when parts.Length >= 2:
                    groupRules.Add(string.Join("|", parts.Skip(1)));
                    break;
                case "FIREWALL" when parts.Length >= 2:
                    warnings.Add($"wykryto zaporę innej firmy: {parts[1]} - może omijać reguły tego programu");
                    break;
            }
        }
        if (groupRules.Count > 0)
            warnings.Add($"zasady grupy dodają reguły zezwalające ({groupRules.Count}): " +
                         string.Join(", ", groupRules.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).Take(5)));
        return warnings;
    }
}
