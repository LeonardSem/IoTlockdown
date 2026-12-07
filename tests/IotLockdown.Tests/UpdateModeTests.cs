using IotLockdown.Core;
using IotLockdown.Model;
using Xunit;

namespace IotLockdown.Tests;

public class UpdateModeTests
{
    [Theory]
    [InlineData(false, null, LockMode.Off)]
    [InlineData(false, "UpdatesOnly", LockMode.Off)] // znacznik bez kopii stanu nic nie znaczy
    [InlineData(true, null, LockMode.Locked)] // blokada założona wersją 1.0
    [InlineData(true, "śmieci", LockMode.Locked)]
    [InlineData(true, "UpdatesOnly", LockMode.UpdatesOnly)]
    [InlineData(true, "RollingBack", LockMode.RollingBack)]
    [InlineData(true, "RollingBackKeepUpdates", LockMode.RollingBackKeepUpdates)]
    [InlineData(true, "RestoringUpdates", LockMode.RestoringUpdates)]
    public void Mode_is_read_from_state_and_mark(bool hasState, string? mark, LockMode expected) =>
        Assert.Equal(expected, LockdownEngine.ParseMode(hasState, mark));

    private static readonly NetState Net = new(new[] { "192.168.1.1" }, Dhcp: false);

    [Fact]
    public void Updates_are_blocked_by_default_also_for_old_config_files()
    {
        var cfg = Config.FromJson("{ \"Settings\": { \"AllowNtp\": true } }");

        Assert.True(cfg.Settings.BlockUpdates);
        Assert.DoesNotContain(RuleBuilder.Build(cfg, Net), r => r.Name == "IOT Windows Update");
    }

    [Fact]
    public void Allowed_updates_open_only_web_ports_for_svchost()
    {
        var rules = RuleBuilder.Build(new Config { Settings = { BlockUpdates = false } }, Net);

        var rule = Assert.Single(rules, r => r.Name == "IOT Windows Update");
        Assert.False(rule.Inbound);
        Assert.Equal(RuleBuilder.Tcp, rule.Protocol);
        Assert.Equal("80,443", rule.RemotePorts);
        Assert.Equal(RuleBuilder.Svchost, rule.Program);
    }
}
