using System.Security;
using System.Text;

namespace IotLockdown.Core;

/// <summary>Zadania harmonogramu uruchamiane jako SYSTEM: strażnik (cyklicznie) i jednorazowy powrót.</summary>
public static class GuardTask
{
    public const string GuardName = "IOT-Lockdown-Guard";
    public const string RevertName = "IOT-Lockdown-Revert";
    public const int GuardMinutes = 5;
    public const int RevertRetryMinutes = 2;

    public static void CreateGuard()
    {
        var triggers = $"""
                <BootTrigger><Enabled>true</Enabled></BootTrigger>
                <TimeTrigger>
                  <Repetition><Interval>PT{GuardMinutes}M</Interval><StopAtDurationEnd>false</StopAtDurationEnd></Repetition>
                  <StartBoundary>{DateTime.Now.AddMinutes(1):yyyy-MM-ddTHH:mm:ss}</StartBoundary>
                  <Enabled>true</Enabled>
                </TimeTrigger>
            """;
        Create(GuardName, triggers, "--guard");
    }

    public static void CreateRevert(DateTime when)
    {
        // Powtarzane aż do udanego powrotu, który sam usuwa zadanie
        var triggers = $"""
                <TimeTrigger>
                  <Repetition><Interval>PT{RevertRetryMinutes}M</Interval><StopAtDurationEnd>false</StopAtDurationEnd></Repetition>
                  <StartBoundary>{when:yyyy-MM-ddTHH:mm:ss}</StartBoundary>
                  <Enabled>true</Enabled>
                </TimeTrigger>
            """;
        Create(RevertName, triggers, "--revert-pending");
    }

    public static bool Exists(string name) => Native.Run("schtasks.exe", $"/query /tn \"{name}\"").Code == 0;

    public static void Delete(string name) => Native.Run("schtasks.exe", $"/delete /tn \"{name}\" /f");

    private static void Create(string name, string triggers, string arguments)
    {
        var xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <Triggers>
            {triggers}
              </Triggers>
              <Principals>
                <Principal id="Author"><UserId>S-1-5-18</UserId><RunLevel>HighestAvailable</RunLevel></Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <StartWhenAvailable>true</StartWhenAvailable>
                <ExecutionTimeLimit>PT10M</ExecutionTimeLimit>
                <Enabled>true</Enabled>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{SecurityElement.Escape(Paths.InstalledExe)}</Command>
                  <Arguments>{arguments}</Arguments>
                </Exec>
              </Actions>
            </Task>
            """;
        var file = Path.Combine(Paths.InstallDir, name + ".xml");
        File.WriteAllText(file, xml, Encoding.Unicode);
        try
        {
            var (code, output) = Native.Run("schtasks.exe", $"/create /tn \"{name}\" /xml \"{file}\" /f");
            if (code != 0) throw new InvalidOperationException($"Nie udało się zarejestrować zadania {name}: {output.Trim()}");
        }
        finally { File.Delete(file); }
    }
}
