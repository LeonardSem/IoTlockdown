using IotLockdown.Model;

namespace IotLockdown.Core;

/// <summary>Jedna reguła zezwalająca zapory. Protocol: null = dowolny, 6 = TCP, 17 = UDP, 1 = ICMPv4.</summary>
public sealed record RuleSpec(
    string Name,
    bool Inbound,
    int? Protocol = null,
    string? Program = null,
    string RemoteAddresses = "*",
    string? RemotePorts = null,
    string? LocalPorts = null,
    string? IcmpTypes = null)
{
    public string Key => string.Join("|", Name, Inbound, Protocol, Program?.ToLowerInvariant(),
        RemoteAddresses, RemotePorts, LocalPorts, IcmpTypes);

    public override string ToString() =>
        $"{Name,-44} {(Inbound ? "IN " : "OUT")} proto={Protocol?.ToString() ?? "*",-3} adres={RemoteAddresses}" +
        (RemotePorts != null ? $" port-zdalny={RemotePorts}" : "") +
        (LocalPorts != null ? $" port-lokalny={LocalPorts}" : "") +
        (IcmpTypes != null ? $" icmp={IcmpTypes}" : "") +
        (Program != null ? $" program={Program}" : "");
}

public sealed record NetState(IReadOnlyList<string> DnsServers, bool Dhcp);

public static class RuleBuilder
{
    public const int Tcp = 6, Udp = 17, Icmp4 = 1;

    /// <summary>Podsieć kart + rozgłoszenia i multicast (wykrywanie urządzeń); żaden z tych adresów nie wychodzi poza LAN.</summary>
    public const string LanAddresses = "LocalSubnet,255.255.255.255,224.0.0.0/4";

    public static string Svchost =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "svchost.exe");

    public static List<RuleSpec> Build(Config cfg, NetState net)
    {
        var rules = new List<RuleSpec>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(RuleSpec spec)
        {
            // Znak | w nazwie (np. z opisu pliku) wywróciłby tworzenie reguły
            var baseName = spec.Name.Replace('|', '-');
            var name = baseName;
            for (var i = 2; !used.Add(name); i++) name = $"{baseName} #{i}";
            rules.Add(spec with { Name = name });
        }

        // Bez ograniczenia do usługi Dnscache: na Windows 11 taka reguła się nie dopasowywała
        if (net.DnsServers.Count > 0)
        {
            var dns = string.Join(",", net.DnsServers);
            Add(new RuleSpec("IOT DNS UDP", false, Udp, Svchost, dns, RemotePorts: "53"));
            Add(new RuleSpec("IOT DNS TCP", false, Tcp, Svchost, dns, RemotePorts: "53"));
        }

        if (net.Dhcp)
        {
            Add(new RuleSpec("IOT DHCP (wych.)", false, Udp, Svchost, RemotePorts: "67", LocalPorts: "68"));
            Add(new RuleSpec("IOT DHCP (przych.)", true, Udp, Svchost, RemotePorts: "67", LocalPorts: "68"));
        }

        // "Fragmentation needed" - bez niego połączenia TCP zawieszają się przy mniejszym MTU (LTE)
        Add(new RuleSpec("IOT ICMP fragmentacja (przych.)", true, Icmp4, IcmpTypes: "3:4"));

        if (cfg.Settings.AllowNtp)
            Add(new RuleSpec("IOT NTP", false, Udp, Svchost, RemotePorts: "123"));

        // Otwiera te porty wszystkim usługom w svchost, nie tylko aktualizacjom - dlatego tylko na wyraźny wybór
        if (!cfg.Settings.BlockUpdates)
            Add(new RuleSpec("IOT Windows Update", false, Tcp, Svchost, RemotePorts: "80,443"));

        if (cfg.Settings.AllowPing)
        {
            Add(new RuleSpec("IOT Ping (wych.)", false, Icmp4, IcmpTypes: "8:*"));
            Add(new RuleSpec("IOT Ping (przych.)", true, Icmp4, RemoteAddresses: "LocalSubnet", IcmpTypes: "8:*"));
        }

        // Wpisy niedozwolone (np. svchost z konfiguracji wersji 1.0) są pomijane
        foreach (var p in cfg.Programs.Where(p => p.Enabled && InputCheck.ProgramError(p.Path) == null))
        {
            var addr = p.Scope switch
            {
                RuleScope.Internet => "*",
                RuleScope.Lan => LanAddresses,
                _ => InputCheck.Normalize(p.Addresses),
            };
            // Pełny dostęp nie ma zawężenia do portów
            var ports = p.Scope == RuleScope.Internet ? "" : InputCheck.Normalize(p.Ports);
            var proto = p.Scope == RuleScope.Internet ? RuleProto.Both : p.Protocol;
            AddPair($"IOT {p.Name}", p.Path, addr, proto, ports, p.Inbound);
        }

        foreach (var a in cfg.Addresses.Where(a => a.Enabled))
            AddPair($"IOT {a.Name}", null, InputCheck.Normalize(a.Address), a.Protocol, InputCheck.Normalize(a.Ports), a.Inbound);

        return rules;

        void AddPair(string name, string? program, string addr, RuleProto proto, string ports, bool inbound)
        {
            var hasPorts = ports.Length > 0;
            int?[] protos = proto switch
            {
                RuleProto.Tcp => new int?[] { Tcp },
                RuleProto.Udp => new int?[] { Udp },
                _ => hasPorts ? new int?[] { Tcp, Udp } : new int?[] { null },
            };
            foreach (var pr in protos)
            {
                var tag = pr switch { Tcp => " TCP", Udp => " UDP", _ => "" };
                Add(new RuleSpec($"{name}{tag} (wych.)", false, pr, program, addr, RemotePorts: hasPorts ? ports : null));
                if (inbound)
                    Add(new RuleSpec($"{name}{tag} (przych.)", true, pr, program, addr, LocalPorts: hasPorts ? ports : null));
            }
        }
    }
}
