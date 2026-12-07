namespace IotLockdown.Core;

/// <summary>
/// Wykrywa to, co osłabia blokadę, a czego program nie zmienia: zasady grupy i zapory innych firm.
/// </summary>
public static class ExternalPolicy
{
    private const string Script =
        "Get-NetFirewallProfile -PolicyStore ActiveStore | ForEach-Object " +
        "{ 'PROFILE|' + $_.Name + '|' + $_.Enabled + '|' + $_.DefaultInboundAction + '|' + $_.DefaultOutboundAction }; " +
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

    public static List<string> Parse(string output)
    {
        var warnings = new List<string>();
        var groupRules = new List<string>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split('|');
            switch (parts[0])
            {
                case "PROFILE" when parts.Length == 5 && (parts[2] != "True" || parts[3] != "Block" || parts[4] != "Block"):
                    warnings.Add($"profil zapory {parts[1]} faktycznie nie blokuje (włączony: {parts[2]}, " +
                                 $"przychodzące: {parts[3]}, wychodzące: {parts[4]}) - sprawdź zasady grupy");
                    break;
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
