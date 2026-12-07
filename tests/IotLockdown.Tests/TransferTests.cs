using IotLockdown.Core;
using IotLockdown.Model;
using Xunit;

namespace IotLockdown.Tests;

public class TransferTests
{
    private static Config Sample()
    {
        var cfg = new Config { Settings = { AllowPing = true, BlockUpdates = false, PasswordHash = Password.Hash("tajne123") } };
        cfg.Programs.Add(new ProgramRule { Name = "A", Path = @"D:\Narzedzia\a.exe", Scope = RuleScope.Lan, Ports = "7777" });
        cfg.Programs.Add(new ProgramRule { Name = "B", Path = @"D:\Narzedzia\b.exe" });
        cfg.Programs.Add(new ProgramRule { Name = "C", Path = @"D:\Narzedzia\c.exe" });
        cfg.Addresses.Add(new AddressRule { Name = "PJLink", Address = "192.168.1.103", Ports = "4352" });
        return cfg;
    }

    [Fact]
    public void Export_then_import_keeps_everything_and_password_only_on_request()
    {
        var cfg = Sample();

        var withPassword = ConfigTransfer.Parse(ConfigTransfer.Export(cfg, includePassword: true), out var errors);
        var without = ConfigTransfer.Parse(ConfigTransfer.Export(cfg, includePassword: false), out _);

        Assert.Empty(errors);
        Assert.Equal(cfg.ToJson(), withPassword!.ToJson());
        Assert.Null(without!.Settings.PasswordHash);
        Assert.NotNull(cfg.Settings.PasswordHash); // eksport nie zmienia oryginału
    }

    [Fact]
    public void Longest_matching_folder_becomes_a_variable()
    {
        var folders = new[] { ("USERPROFILE", @"C:\Users\jan"), ("LOCALAPPDATA", @"C:\Users\jan\AppData\Local") };

        Assert.Equal(@"%LOCALAPPDATA%\x\a.exe", ConfigTransfer.CollapsePath(@"c:\users\jan\appdata\local\x\a.exe", folders));
        Assert.Equal(@"C:\Users\janina\a.exe", ConfigTransfer.CollapsePath(@"C:\Users\janina\a.exe", folders));
    }

    [Theory]
    [InlineData("{ urwany")]
    [InlineData("{}")]
    [InlineData("""{"Format":"IotLockdown","Version":99,"Programs":[],"Addresses":[],"Settings":{}}""")]
    [InlineData("""{"Format":"IotLockdown","Version":1,"Programs":[null],"Addresses":[],"Settings":{}}""")]
    [InlineData("""{"Format":"IotLockdown","Version":1,"Programs":[{"Name":"s","Path":"%SystemRoot%\\System32\\svchost.exe"}],"Addresses":[],"Settings":{}}""")]
    [InlineData("""{"Format":"IotLockdown","Version":1,"Programs":[{"Name":"s","Path":"C:\\x.bat"}],"Addresses":[],"Settings":{}}""")]
    [InlineData("""{"Format":"IotLockdown","Version":1,"Programs":[],"Addresses":[{"Name":"a","Address":"tablet"}],"Settings":{}}""")]
    [InlineData("""{"Format":"IotLockdown","Version":1,"Programs":[],"Addresses":[],"Settings":{"PasswordHash":"zepsute"}}""")]
    public void Invalid_files_are_rejected_as_a_whole(string json)
    {
        Assert.Null(ConfigTransfer.Parse(json, out var errors));
        Assert.NotEmpty(errors);
    }

    [Fact]
    public void Missing_programs_must_be_decided_and_ignored_ones_are_not_imported()
    {
        var plan = new ImportPlan(Sample(), path => path.EndsWith("a.exe"));
        Assert.Equal(new[] { "B", "C" }, plan.Missing.Select(m => m.Rule.Name));
        Assert.False(plan.Ready);

        plan.Missing[0].NewPath = @"E:\inne\b.exe";
        Assert.Throws<InvalidOperationException>(() => plan.Resolve());
        plan.Missing[1].Ignore = true;

        var result = plan.Resolve();

        Assert.Equal(new[] { "A", "B" }, result.Programs.Select(p => p.Name));
        Assert.Equal(@"E:\inne\b.exe", result.Programs[1].Path);
        Assert.Equal(3, plan.Config.Programs.Count); // plan nie zmienia wczytanych danych
    }
}
