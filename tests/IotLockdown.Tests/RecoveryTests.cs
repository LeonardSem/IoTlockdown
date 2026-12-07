using IotLockdown.Core;
using Xunit;

namespace IotLockdown.Tests;

public class RecoveryTests
{
    private static readonly DateTime Deadline = new(2026, 1, 1, 12, 0, 0);

    [Theory]
    [InlineData(-60, false)] // instancja zadania, która doczekała się końca stosowania przed nowym terminem
    [InlineData(-6, false)]
    [InlineData(-1, true)] // harmonogram obcina ułamki sekund
    [InlineData(0, true)]
    [InlineData(3600, true)]
    public void Revert_task_acts_only_after_the_deadline(int offsetSeconds, bool due) =>
        Assert.Equal(due, LockdownEngine.IsDue(Deadline.AddSeconds(offsetSeconds), Deadline));

    [Fact]
    public void Only_adapters_that_disappeared_are_reported_missing()
    {
        var missing = SystemState.MissingAdapters(new[] { "Ethernet", "USB LAN" }, new[] { "ethernet", "Wi-Fi" });

        Assert.Equal(new[] { "USB LAN" }, missing);
    }

    [Fact]
    public void Atomic_write_replaces_the_file_and_leaves_no_temp_file()
    {
        var path = Path.GetTempFileName();
        try
        {
            Files.WriteAtomic(path, "pierwszy");
            Files.WriteAtomic(path, "drugi");

            Assert.Equal("drugi", File.ReadAllText(path));
            Assert.False(File.Exists(path + ".tmp"));
        }
        finally { File.Delete(path); }
    }
}
