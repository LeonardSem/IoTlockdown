using IotLockdown.Core;
using IotLockdown.Model;
using Xunit;

namespace IotLockdown.Tests;

public class GuardTests
{
    private static void InTempFolder(Action<string, string> test)
    {
        var folder = Directory.CreateTempSubdirectory("iot-test-").FullName;
        try { test(Path.Combine(folder, "config.json"), Path.Combine(folder, "config.lastgood.json")); }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void Damaged_config_falls_back_to_last_good_copy() => InTempFolder((path, fallback) =>
    {
        File.WriteAllText(path, "{ urwany");
        new Config { Settings = { AllowPing = true } }.Save(fallback);

        var cfg = Config.LoadWithFallback(path, fallback, out var usedFallback);

        Assert.True(usedFallback);
        Assert.True(cfg!.Settings.AllowPing);
    });

    [Fact]
    public void Nothing_readable_gives_null_instead_of_empty_list() => InTempFolder((path, fallback) =>
    {
        File.WriteAllText(path, "");

        Assert.Null(Config.LoadWithFallback(path, fallback, out var usedFallback));
        Assert.False(usedFallback);
    });

    [Fact]
    public void Blocking_profiles_without_group_rules_give_no_warnings() =>
        Assert.Empty(ExternalPolicy.Parse("PROFILE|Domain|True|Block|Block\r\nPROFILE|Public|True|Block|Block\r\n"));

    [Fact]
    public void Open_profile_group_rule_and_foreign_firewall_are_reported()
    {
        var warnings = ExternalPolicy.Parse("PROFILE|Public|True|Block|Allow\nGPO|Zdalna pomoc\nFIREWALL|Inna Zapora\n");

        Assert.Equal(3, warnings.Count);
        Assert.Contains(warnings, w => w.Contains("Public"));
        Assert.Contains(warnings, w => w.Contains("Zdalna pomoc"));
        Assert.Contains(warnings, w => w.Contains("Inna Zapora"));
    }

    [Fact]
    public void Only_weakened_profiles_are_listed_for_the_log()
    {
        var weak = ExternalPolicy.WeakProfiles("PROFILE|Domain|True|Block|Block\r\nPROFILE|Public|False|Block|Block\r\n");

        var profile = Assert.Single(weak);
        Assert.Equal("Public", profile.Name);
        Assert.Contains("włączony: False", profile.State);
    }

    [Fact]
    public void Update_policies_use_only_types_the_registry_writer_handles() =>
        Assert.All(SystemState.UpdatePolicies, p => Assert.True(p.Value is int or string));
}
