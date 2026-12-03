using IotLockdown.Core;
using Xunit;

namespace IotLockdown.Tests;

public class NativeTests
{
    // Regresja: komunikaty postępu PowerShella (CLIXML na stderr) trafiały do listy kart z IPv6 w state.json
    [Fact]
    public void PowerShell_output_contains_only_command_results()
    {
        var (code, output) = Native.PowerShell(
            "Get-NetAdapterBinding -ComponentID ms_tcpip6 | Where-Object Enabled | ForEach-Object Name; 'zażółć'");

        Assert.Equal(0, code);
        Assert.DoesNotContain("CLIXML", output);
        Assert.DoesNotContain("<Objs", output);
        Assert.Equal("zażółć", output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Last());
    }

    [Fact]
    public void PowerShell_failure_returns_readable_error()
    {
        var (code, output) = Native.PowerShell("Enable-NetAdapterBinding -Name 'nie-ma-takiej-karty' -ComponentID ms_tcpip6");

        Assert.NotEqual(0, code);
        Assert.DoesNotContain("<Objs", output);
        Assert.Contains("nie-ma-takiej-karty", output);
    }
}
