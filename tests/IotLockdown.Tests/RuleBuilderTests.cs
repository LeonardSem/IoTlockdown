using IotLockdown.Core;
using IotLockdown.Model;
using Xunit;

namespace IotLockdown.Tests;

public class RuleBuilderTests
{
    private static readonly NetState Net = new(new[] { "192.168.1.1" }, Dhcp: false);

    private static List<RuleSpec> Build(Config cfg, NetState? net = null) => RuleBuilder.Build(cfg, net ?? Net);

    [Fact]
    public void Dns_is_allowed_for_svchost_to_detected_servers_only()
    {
        var dns = Build(new Config()).Where(r => r.Name.StartsWith("IOT DNS")).ToList();

        Assert.Equal(2, dns.Count);
        Assert.All(dns, r =>
        {
            Assert.False(r.Inbound);
            Assert.Equal("192.168.1.1", r.RemoteAddresses);
            Assert.Equal("53", r.RemotePorts);
            Assert.EndsWith("svchost.exe", r.Program);
        });
        Assert.Equal(new int?[] { RuleBuilder.Udp, RuleBuilder.Tcp }, dns.Select(r => r.Protocol));
    }

    [Fact]
    public void No_dns_rule_without_dns_server()
    {
        var rules = Build(new Config(), new NetState(Array.Empty<string>(), false));
        Assert.DoesNotContain(rules, r => r.Name.Contains("DNS"));
    }

    [Fact]
    public void Dhcp_rules_only_when_adapter_uses_dhcp()
    {
        Assert.DoesNotContain(Build(new Config()), r => r.Name.Contains("DHCP"));
        Assert.Equal(2, Build(new Config(), Net with { Dhcp = true }).Count(r => r.Name.Contains("DHCP")));
    }

    [Fact]
    public void Ntp_and_ping_follow_settings()
    {
        var off = Build(new Config { Settings = { AllowNtp = false, AllowPing = false } });
        Assert.DoesNotContain(off, r => r.Name.Contains("NTP") || r.Name.Contains("Ping"));

        var on = Build(new Config { Settings = { AllowNtp = true, AllowPing = true } });
        Assert.Contains(on, r => r.Name == "IOT NTP" && r.RemotePorts == "123" && r.Protocol == RuleBuilder.Udp);
        var pingIn = Assert.Single(on, r => r.Name == "IOT Ping (przych.)");
        Assert.Equal("LocalSubnet", pingIn.RemoteAddresses);
    }

    [Fact]
    public void Internet_scope_gives_full_access_and_ignores_ports()
    {
        var cfg = new Config();
        cfg.Programs.Add(new ProgramRule
        {
            Name = "RustDesk", Path = @"D:\Program Files\RustDesk\rustdesk.exe",
            Scope = RuleScope.Internet, Ports = "21115", Protocol = RuleProto.Tcp, Inbound = true,
        });

        var rules = Build(cfg).Where(r => r.Name.StartsWith("IOT RustDesk")).ToList();

        Assert.Equal(2, rules.Count);
        Assert.All(rules, r =>
        {
            Assert.Null(r.Protocol);
            Assert.Equal("*", r.RemoteAddresses);
            Assert.Null(r.RemotePorts);
            Assert.Null(r.LocalPorts);
        });
        Assert.Single(rules, r => r.Inbound);
    }

    [Fact]
    public void Lan_scope_never_reaches_beyond_local_network()
    {
        var cfg = new Config();
        cfg.Programs.Add(new ProgramRule { Name = "Gra", Path = @"C:\gra.exe", Scope = RuleScope.Lan });

        var rule = Assert.Single(Build(cfg), r => r.Name.StartsWith("IOT Gra"));

        Assert.False(rule.Inbound);
        Assert.Equal(RuleBuilder.LanAddresses, rule.RemoteAddresses);
        Assert.Null(rule.Protocol);
    }

    [Fact]
    public void Lan_ports_are_remote_for_outbound_and_local_for_inbound()
    {
        var cfg = new Config();
        cfg.Programs.Add(new ProgramRule
        {
            Name = "Gra", Path = @"C:\gra.exe", Scope = RuleScope.Lan,
            Protocol = RuleProto.Both, Ports = "7777, 7780-7790", Inbound = true,
        });

        var rules = Build(cfg).Where(r => r.Name.StartsWith("IOT Gra")).ToList();

        Assert.Equal(4, rules.Count); // TCP i UDP, w obu kierunkach
        Assert.All(rules, r => Assert.Equal(RuleBuilder.LanAddresses, r.RemoteAddresses));
        Assert.All(rules.Where(r => !r.Inbound), r => { Assert.Equal("7777,7780-7790", r.RemotePorts); Assert.Null(r.LocalPorts); });
        Assert.All(rules.Where(r => r.Inbound), r => { Assert.Equal("7777,7780-7790", r.LocalPorts); Assert.Null(r.RemotePorts); });
    }

    [Fact]
    public void Address_scope_uses_given_addresses()
    {
        var cfg = new Config();
        cfg.Programs.Add(new ProgramRule
        {
            Name = "Gra", Path = @"C:\gra.exe", Scope = RuleScope.Address,
            Addresses = "192.168.1.50", Protocol = RuleProto.Tcp, Ports = "7777",
        });

        var rule = Assert.Single(Build(cfg), r => r.Name.StartsWith("IOT Gra"));

        Assert.Equal("192.168.1.50", rule.RemoteAddresses);
        Assert.Equal(RuleBuilder.Tcp, rule.Protocol);
        Assert.Equal("7777", rule.RemotePorts);
    }

    [Fact]
    public void Address_rule_has_no_program()
    {
        var cfg = new Config();
        cfg.Addresses.Add(new AddressRule { Name = "PJLink", Address = "192.168.1.103", Protocol = RuleProto.Tcp, Ports = "4352" });

        var rule = Assert.Single(Build(cfg), r => r.Name.StartsWith("IOT PJLink"));

        Assert.Null(rule.Program);
        Assert.False(rule.Inbound);
        Assert.Equal("192.168.1.103", rule.RemoteAddresses);
        Assert.Equal("4352", rule.RemotePorts);
    }

    [Fact]
    public void Disabled_entries_produce_no_rules()
    {
        var cfg = new Config();
        cfg.Programs.Add(new ProgramRule { Enabled = false, Name = "X", Path = @"C:\x.exe" });
        cfg.Addresses.Add(new AddressRule { Enabled = false, Name = "Y", Address = "10.0.0.1" });

        Assert.DoesNotContain(Build(cfg), r => r.Name.StartsWith("IOT X") || r.Name.StartsWith("IOT Y"));
    }

    [Fact]
    public void Rule_names_are_unique_even_for_duplicate_entries()
    {
        var cfg = new Config();
        cfg.Programs.Add(new ProgramRule { Name = "App", Path = @"C:\a.exe" });
        cfg.Programs.Add(new ProgramRule { Name = "App", Path = @"C:\b.exe" });

        var names = Build(cfg).Select(r => r.Name).ToList();

        Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void Config_survives_json_round_trip()
    {
        var cfg = new Config { Settings = { AllowPing = true, PasswordHash = "x" } };
        cfg.Programs.Add(new ProgramRule { Name = "Gra", Path = @"C:\gra.exe", Scope = RuleScope.Lan, Ports = "7777", Inbound = true });
        cfg.Addresses.Add(new AddressRule { Name = "PJLink", Address = "192.168.1.103", Ports = "4352" });

        var json = cfg.ToJson();

        Assert.Contains("\"Lan\"", json); // zasięg zapisany czytelnie, nie liczbą
        Assert.Equal(json, Config.FromJson(json).ToJson());
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("80", true)]
    [InlineData("80, 443,7000-7010", true)]
    [InlineData("0", false)]
    [InlineData("70000", false)]
    [InlineData("90-80", false)]
    [InlineData("abc", false)]
    public void Ports_validation(string text, bool valid) => Assert.Equal(valid, InputCheck.Ports(text));

    [Theory]
    [InlineData("192.168.1.50", true)]
    [InlineData("192.168.1.0/24, 10.0.0.5", true)]
    [InlineData("192.168.1.10-192.168.1.20", true)]
    [InlineData("", false)]
    [InlineData("192.168.1.0/33", false)]
    [InlineData("tablet", false)]
    public void Addresses_validation(string text, bool valid) => Assert.Equal(valid, InputCheck.Addresses(text));

    [Fact]
    public void Password_hash_verifies_only_the_right_password()
    {
        var hash = Password.Hash("tajne123");

        Assert.True(Password.Verify("tajne123", hash));
        Assert.False(Password.Verify("inne", hash));
        Assert.False(Password.Verify("tajne123", "uszkodzony"));
        Assert.NotEqual(hash, Password.Hash("tajne123")); // losowa sól
    }
}
