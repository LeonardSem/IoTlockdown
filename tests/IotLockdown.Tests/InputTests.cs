using IotLockdown.Core;
using IotLockdown.Model;
using Xunit;

namespace IotLockdown.Tests;

public class InputTests
{
    [Theory]
    [InlineData(@"C:\gra.exe", true)]
    [InlineData(@"C:\Skrypty\start.bat", false)]
    [InlineData(@"C:\Skrypty\start.ps1", false)]
    [InlineData(@"C:\Skrot.lnk", false)]
    public void Only_exe_files_can_be_allowed(string path, bool allowed) =>
        Assert.Equal(allowed, InputCheck.ProgramError(path) == null);

    [Fact]
    public void Svchost_is_rejected_and_gets_no_rule_even_from_old_config()
    {
        var path = RuleBuilder.Svchost.ToUpperInvariant();
        Assert.NotNull(InputCheck.ProgramError(path));

        var cfg = new Config();
        cfg.Programs.Add(new ProgramRule { Name = "Zakazany", Path = path });
        var rules = RuleBuilder.Build(cfg, new NetState(Array.Empty<string>(), false));

        Assert.DoesNotContain(rules, r => r.Name.Contains("Zakazany"));
    }

    [Theory]
    [InlineData("192.168.1", false)]
    [InlineData("5", false)]
    [InlineData("192.168.1.20-192.168.1.10", false)]
    [InlineData("192.168.1.10-192.168.1.10", true)]
    [InlineData("fe80::1", true)]
    public void Addresses_must_be_complete_and_ranges_ordered(string text, bool valid) =>
        Assert.Equal(valid, InputCheck.Addresses(text));

    [Fact]
    public void Pipe_in_name_is_rejected_and_replaced_in_rule_names()
    {
        Assert.NotNull(InputCheck.NameError("a|b"));
        Assert.NotNull(InputCheck.NameError("ALL"));
        Assert.Null(InputCheck.NameError("PJLink"));

        var cfg = new Config();
        cfg.Addresses.Add(new AddressRule { Name = "a|b", Address = "10.0.0.1" });
        var rules = RuleBuilder.Build(cfg, new NetState(Array.Empty<string>(), false));

        Assert.DoesNotContain(rules, r => r.Name.Contains('|'));
    }

    [Theory]
    [InlineData("8.8.8.8", "", RuleProto.Tcp, true)]
    [InlineData("0.0.0.0/0", "443", RuleProto.Both, true)]
    [InlineData("8.8.8.8", "1-1000", RuleProto.Tcp, true)]
    [InlineData("8.8.8.8", "4352", RuleProto.Tcp, false)]
    [InlineData("8.8.8.8", "443", RuleProto.Udp, false)]
    [InlineData("192.168.1.103", "", RuleProto.Tcp, false)]
    public void Web_access_to_internet_for_all_programs_is_detected(string address, string ports, RuleProto proto, bool warns) =>
        Assert.Equal(warns, InputCheck.OpensWebToInternet(address, ports, proto));
}
