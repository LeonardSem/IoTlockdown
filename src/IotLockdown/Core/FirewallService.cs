namespace IotLockdown.Core;

public sealed class SnapEntry
{
    public string SpecKey { get; set; } = "";
    public string Fingerprint { get; set; } = "";
}

/// <summary>Zapis tego, co program sam utworzył w zaporze - strażnik porównuje z nim stan faktyczny.</summary>
public sealed class RuleSnapshot
{
    public Dictionary<string, SnapEntry> Rules { get; set; } = new();
    public List<string> DnsServers { get; set; } = new();
    public bool Dhcp { get; set; }
}

/// <summary>Reguły Zapory Windows przez COM (HNetCfg.FwPolicy2); ustawienia profili przez netsh.</summary>
public sealed class FirewallService
{
    public const string Group = "IOT-Lockdown";
    private const int DirIn = 1, DirOut = 2, ActionAllow = 1, AllProfiles = 0x7FFFFFFF;

    private readonly dynamic _policy =
        Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2")
                                 ?? throw new InvalidOperationException("Brak interfejsu Zapory Windows (HNetCfg.FwPolicy2)"))!;

    private static string S(object? value) => value?.ToString() ?? "";

    private static string Fingerprint(dynamic r) => string.Join("|",
        S(r.Name), S(r.Direction), S(r.Protocol), S(r.ApplicationName).ToLowerInvariant(), S(r.serviceName),
        S(r.RemoteAddresses), S(r.RemotePorts), S(r.LocalAddresses), S(r.LocalPorts), S(r.IcmpTypesAndCodes),
        S(r.Enabled), S(r.Action), S(r.Profiles), S(r.InterfaceTypes), S(r.EdgeTraversal), S(r.Grouping));

    public (int Total, int Enabled, int Ours) Count()
    {
        int total = 0, enabled = 0, ours = 0;
        foreach (dynamic r in _policy.Rules)
        {
            total++;
            if ((bool)r.Enabled) enabled++;
            if (S(r.Grouping) == Group) ours++;
        }
        return (total, enabled, ours);
    }

    /// <summary>
    /// Doprowadza reguły grupy do zgodności ze specyfikacją. Reguły niezmienione nie są ruszane,
    /// więc trwające połączenia (np. sesja zdalna) nie tracą swojej reguły.
    /// </summary>
    /// <param name="tolerant">true = błąd jednej reguły nie przerywa tworzenia pozostałych.</param>
    public int Sync(IReadOnlyList<RuleSpec> specs, RuleSnapshot snapshot, Action<string> log, bool tolerant = false)
    {
        var existing = new Dictionary<string, List<string>>();
        foreach (dynamic r in _policy.Rules)
        {
            if (S(r.Grouping) != Group) continue;
            string name = S(r.Name);
            if (!existing.TryGetValue(name, out var list)) existing[name] = list = new List<string>();
            list.Add(Fingerprint(r));
        }

        var changed = 0;
        var newSnap = new Dictionary<string, SnapEntry>();
        foreach (var spec in specs)
        {
            existing.TryGetValue(spec.Name, out var present);
            if (present is { Count: 1 }
                && snapshot.Rules.TryGetValue(spec.Name, out var entry)
                && entry.SpecKey == spec.Key && entry.Fingerprint == present[0])
            {
                newSnap[spec.Name] = entry;
                continue;
            }

            try
            {
                for (var i = 0; i < (present?.Count ?? 0); i++) _policy.Rules.Remove(spec.Name);
                _policy.Rules.Add(Create(spec));
                newSnap[spec.Name] = new SnapEntry { SpecKey = spec.Key, Fingerprint = Fingerprint(_policy.Rules.Item(spec.Name)) };
                log($"Reguła {(present == null ? "utworzona" : "odtworzona")}: {spec.Name}");
                changed++;
            }
            catch (Exception ex) when (tolerant)
            {
                log($"BŁĄD: reguła {spec.Name}: {ex.Message}");
            }
        }

        foreach (var (name, list) in existing)
        {
            if (newSnap.ContainsKey(name)) continue;
            for (var i = 0; i < list.Count; i++) _policy.Rules.Remove(name);
            log($"Reguła usunięta: {name}");
            changed++;
        }

        snapshot.Rules = newSnap;
        return changed;
    }

    private static dynamic Create(RuleSpec spec)
    {
        dynamic r = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FWRule")!)!;
        r.Name = spec.Name;
        r.Description = "Utworzone przez IOT-Lockdown";
        r.Grouping = Group;
        r.Direction = spec.Inbound ? DirIn : DirOut;
        r.Action = ActionAllow;
        r.Profiles = AllProfiles;
        if (spec.Program != null) r.ApplicationName = spec.Program;
        // Protokół musi być ustawiony przed portami i typami ICMP
        if (spec.Protocol is int proto) r.Protocol = proto;
        if (spec.RemoteAddresses != "*") r.RemoteAddresses = spec.RemoteAddresses;
        if (spec.RemotePorts != null) r.RemotePorts = spec.RemotePorts;
        if (spec.LocalPorts != null) r.LocalPorts = spec.LocalPorts;
        if (spec.IcmpTypes != null) r.IcmpTypesAndCodes = spec.IcmpTypes;
        r.Enabled = true;
        return r;
    }

    /// <summary>Wyłącza (nie usuwa) wszystkie włączone reguły spoza grupy.</summary>
    public int DisableForeign()
    {
        var count = 0;
        foreach (dynamic r in _policy.Rules)
        {
            if (!(bool)r.Enabled || S(r.Grouping) == Group) continue;
            try { r.Enabled = false; count++; }
            catch (Exception) { /* reguła narzucona zasadami grupy - nie da się jej zmienić lokalnie */ }
        }
        return count;
    }

    /// <summary>Zapora włączona, domyślnie blokuj w obie strony. full = także powiadomienia i logowanie.</summary>
    public static void SetProfiles(bool full)
    {
        Netsh("advfirewall set allprofiles state on");
        Netsh("advfirewall set allprofiles firewallpolicy blockinbound,blockoutbound");
        if (!full) return;
        Netsh("advfirewall set allprofiles settings inboundusernotification disable");
        Netsh("advfirewall set allprofiles settings unicastresponsetomulticast disable");
        Netsh("advfirewall set allprofiles logging droppedconnections enable");
        Netsh("advfirewall set allprofiles logging maxfilesize 16384");
    }

    private static void Netsh(string args)
    {
        var (code, output) = Native.Run("netsh.exe", args);
        if (code != 0) throw new InvalidOperationException($"netsh {args} - kod {code}: {output.Trim()}");
    }
}
