using System.Text.Json;
using IotLockdown.Model;

namespace IotLockdown.Core;

public sealed class PendingInfo
{
    /// <summary>true = po braku potwierdzenia wracamy do config.previous.json; false = pełne wycofanie.</summary>
    public bool HasPrevious { get; set; }
    public DateTime Deadline { get; set; }
    /// <summary>true = powrót już się rozpoczął; takich zmian nie można potwierdzić.</summary>
    public bool Reverting { get; set; }
}

/// <summary>Zakładanie, pilnowanie i wycofywanie blokady. Wspólne dla okna, strażnika i zadania powrotu.</summary>
public sealed class LockdownEngine
{
    public const int ConfirmSeconds = 60;
    private const int RevertTaskSeconds = 90;
    /// <summary>Termin zabezpieczający na czas samego stosowania - działa, gdy program padnie w połowie.</summary>
    private const int ApplyGuardSeconds = 600;
    private const string RollingBackMark = "RollingBack";
    private static readonly string[] GuardServices = { "wuauserv", "UsoSvc", "DoSvc" };

    private readonly Action<string> _log;

    public LockdownEngine(Action<string>? sink = null)
    {
        _log = message =>
        {
            Log(message);
            sink?.Invoke(message);
        };
    }

    public static bool IsLocked => File.Exists(Paths.StateFile);
    public static bool IsPending => File.Exists(Paths.PendingFile);

    /// <summary>Wycofanie zaczęte i niedokończone - ma być ponawiane, a blokada nie może być "naprawiana".</summary>
    public static bool IsRollingBack => IsLocked && File.Exists(Paths.ModeFile)
                                        && File.ReadAllText(Paths.ModeFile).Trim() == RollingBackMark;

    /// <summary>Czy zadanie powrotu ma już działać (zapas 5 s, bo harmonogram obcina ułamki sekund).</summary>
    public static bool IsDue(DateTime now, DateTime deadline) => now >= deadline.AddSeconds(-5);

    public void Apply(Config cfg, bool withPending) => Exclusive(() => ApplyCore(cfg, withPending));

    /// <summary>false = nie ma już czego potwierdzać (zmiany zostały lub właśnie są cofane).</summary>
    public bool Confirm() => Exclusive(() =>
    {
        if (!IsLocked || !IsPending || IsRollingBack || ReadPending().Reverting)
        {
            _log("Potwierdzenie odrzucone - zmiany zostały już cofnięte");
            return false;
        }
        File.Delete(Paths.PendingFile);
        File.Delete(Paths.PrevConfigFile);
        GuardTask.Delete(GuardTask.RevertName);
        _log("Zmiany potwierdzone");
        return true;
    });

    /// <summary>Natychmiastowy powrót (przycisk w oknie lub błąd stosowania).</summary>
    public int RevertPending() => Exclusive(RevertPendingCore);

    /// <summary>Powrót z zadania harmonogramu - dopiero po terminie.</summary>
    public int RevertIfDue() => Exclusive(() =>
    {
        // Instancja, która czekała na koniec stosowania, nie może cofnąć zmian przed nowym terminem
        if (IsLocked && IsPending && !IsDue(DateTime.Now, ReadPending().Deadline)) return 0;
        if (IsPending) _log("Minął termin potwierdzenia - powrót z zadania harmonogramu");
        return RevertPendingCore();
    });

    public int Rollback() => Exclusive(RollbackCore);

    public void Guard() => Exclusive(() =>
    {
        if (!IsLocked)
        {
            CleanupTasks();
            return 0;
        }
        if (IsRollingBack) return RollbackCore();
        if (!File.Exists(Paths.ConfigFile)) return 0;
        if (IsPending)
        {
            // Zadanie powrotu powinno zadziałać samo; strażnik przejmuje to dopiero, gdy zawiodło
            if (DateTime.Now < ReadPending().Deadline.AddMinutes(2)) return 0;
            return RevertPendingCore();
        }
        Enforce(Config.Load(Paths.ConfigFile), full: false);
        SystemState.DisableUpdateServices(GuardServices);
        return 0;
    });

    /// <summary>Zapisuje samo hasło, bez stosowania pozostałych (być może niezatwierdzonych) zmian.</summary>
    public static void SavePasswordHash(string? hash)
    {
        Directory.CreateDirectory(Paths.InstallDir);
        var cfg = Config.Load(Paths.ConfigFile);
        cfg.Settings.PasswordHash = hash;
        cfg.Save(Paths.ConfigFile);
    }

    private int ApplyCore(Config cfg, bool withPending)
    {
        Directory.CreateDirectory(Paths.InstallDir);
        // Najpierw to, co może zawieść bez zmiany czegokolwiek w systemie
        InstallExe();

        var wasLocked = IsLocked;
        var wasRollingBack = IsRollingBack;
        var wasPending = IsPending;
        if (!wasLocked) SystemState.Save(_log);

        var hasPrevious = false;
        if (withPending)
        {
            try
            {
                if (wasPending && !wasRollingBack)
                {
                    // Poprzednie zmiany nadal czekają: punktem powrotu zostaje ostatnia POTWIERDZONA konfiguracja
                    hasPrevious = ReadPending().HasPrevious;
                }
                else
                {
                    hasPrevious = wasLocked && !wasRollingBack && File.Exists(Paths.ConfigFile);
                    if (hasPrevious) File.Copy(Paths.ConfigFile, Paths.PrevConfigFile, true);
                    else File.Delete(Paths.PrevConfigFile);
                }
                SchedulePending(hasPrevious, ApplyGuardSeconds);
            }
            catch when (!wasLocked)
            {
                // Nic jeszcze nie zostało zmienione - nie zostawiamy śladu "blokada założona"
                File.Delete(Paths.PendingFile);
                File.Delete(Paths.StateFile);
                throw;
            }
        }
        File.Delete(Paths.ModeFile);

        cfg.Save(Paths.ConfigFile);
        Enforce(cfg, full: true);
        SystemState.BlockWindowsUpdate(_log);
        SystemState.DisableUpdateServices(SystemState.WuServices, _log);
        SystemState.DisableIPv6(_log);
        GuardTask.CreateGuard();
        // Czas na potwierdzenie liczy się od zakończenia stosowania, nie od jego początku
        if (withPending) SchedulePending(hasPrevious, RevertTaskSeconds);
        _log("Blokada zastosowana");
        return 0;
    }

    private static void SchedulePending(bool hasPrevious, int seconds)
    {
        var deadline = DateTime.Now.AddSeconds(seconds);
        WritePending(new PendingInfo { HasPrevious = hasPrevious, Deadline = deadline });
        GuardTask.CreateRevert(deadline);
    }

    private void Enforce(Config cfg, bool full)
    {
        var snapshot = LoadSnapshot();
        var net = NetworkInfo.Read();
        // Tuż po starcie systemu sieć bywa jeszcze nieaktywna - nie usuwamy wtedy reguł DNS/DHCP
        if (net.DnsServers.Count == 0 && snapshot.DnsServers.Count > 0)
            net = new NetState(snapshot.DnsServers, snapshot.Dhcp);
        snapshot.DnsServers = net.DnsServers.ToList();
        snapshot.Dhcp = net.Dhcp;

        var firewall = new FirewallService();
        // Najpierw własne reguły, dopiero potem blokada - sesja zdalna nie zostaje bez reguły
        var changed = firewall.Sync(RuleBuilder.Build(cfg, net), snapshot, _log);
        File.WriteAllText(Paths.SnapshotFile, JsonSerializer.Serialize(snapshot));
        FirewallService.SetProfiles(full);
        var disabled = firewall.DisableForeign();
        if (full || changed > 0 || disabled > 0)
            _log($"Zapora: zmienione reguły własne: {changed}, wyłączone obce: {disabled}");
    }

    /// <remarks>pending.json i zadania znikają dopiero po udanym powrocie - nieudany zostanie ponowiony.</remarks>
    private int RevertPendingCore()
    {
        if (!IsLocked)
        {
            CleanupTasks();
            return 0;
        }
        if (IsRollingBack) return RollbackCore();
        if (!IsPending)
        {
            GuardTask.Delete(GuardTask.RevertName);
            return 0;
        }

        var pending = ReadPending();
        pending.Reverting = true;
        WritePending(pending);

        if (!pending.HasPrevious || !File.Exists(Paths.PrevConfigFile))
        {
            _log("Brak potwierdzenia - pełne wycofanie blokady");
            return RollbackCore();
        }

        _log("Brak potwierdzenia - powrót do poprzedniej konfiguracji");
        File.Copy(Paths.PrevConfigFile, Paths.ConfigFile, true);
        Enforce(Config.Load(Paths.ConfigFile), full: true);
        File.Delete(Paths.PendingFile);
        File.Delete(Paths.PrevConfigFile);
        GuardTask.Delete(GuardTask.RevertName);
        return 0;
    }

    private int RollbackCore()
    {
        if (!IsLocked) throw new InvalidOperationException("Brak zapisanego stanu początkowego - blokada nie jest założona.");
        // Znacznik najpierw: od tej chwili strażnik ponawia wycofanie zamiast zakładać blokadę
        Files.WriteAtomic(Paths.ModeFile, RollingBackMark);
        EnsureRetryTask();

        var errors = SystemState.Restore(_log);
        if (errors == 0)
        {
            CleanupTasks();
            File.Delete(Paths.SnapshotFile);
            File.Delete(Paths.PrevConfigFile);
            File.Delete(Path.Combine(Paths.InstallDir, "guard.ps1"));
            _log("Blokada w pełni wycofana");
        }
        else _log($"Wycofanie zakończone z błędami ({errors}) - kopie stanu zostają, próba zostanie ponowiona");
        return errors;
    }

    private void EnsureRetryTask()
    {
        try
        {
            if (File.Exists(Paths.InstalledExe) && !GuardTask.Exists(GuardTask.GuardName)) GuardTask.CreateGuard();
        }
        catch (Exception ex) { _log($"Ostrzeżenie: nie udało się zaplanować ponawiania wycofania: {ex.Message}"); }
    }

    private static void CleanupTasks()
    {
        File.Delete(Paths.PendingFile);
        File.Delete(Paths.ModeFile);
        GuardTask.Delete(GuardTask.RevertName);
        GuardTask.Delete(GuardTask.GuardName);
    }

    /// <summary>Strażnik i zadanie powrotu uruchamiają kopię z Program Files, niezależną od miejsca, z którego otwarto okno.</summary>
    private void InstallExe()
    {
        var source = Environment.ProcessPath;
        if (source == null || string.Equals(Path.GetFullPath(source), Paths.InstalledExe, StringComparison.OrdinalIgnoreCase)) return;
        for (var attempt = 1; ; attempt++)
        {
            try { File.Copy(source, Paths.InstalledExe, true); return; }
            catch (IOException) when (attempt < 5) { Thread.Sleep(1000); }
            catch (IOException ex) when (File.Exists(Paths.InstalledExe))
            {
                _log($"Ostrzeżenie: nie udało się zaktualizować kopii programu ({ex.Message}) - używana jest poprzednia");
                return;
            }
        }
    }

    private static void WritePending(PendingInfo info) =>
        Files.WriteAtomic(Paths.PendingFile, JsonSerializer.Serialize(info));

    private static PendingInfo ReadPending()
    {
        try { return JsonSerializer.Deserialize<PendingInfo>(File.ReadAllText(Paths.PendingFile)) ?? new PendingInfo(); }
        catch (Exception ex) when (ex is JsonException or IOException) { return new PendingInfo(); }
    }

    private static RuleSnapshot LoadSnapshot()
    {
        try
        {
            if (File.Exists(Paths.SnapshotFile))
                return JsonSerializer.Deserialize<RuleSnapshot>(File.ReadAllText(Paths.SnapshotFile)) ?? new RuleSnapshot();
        }
        catch (Exception ex) when (ex is JsonException or IOException) { }
        return new RuleSnapshot();
    }

    private static T Exclusive<T>(Func<T> action)
    {
        using var mutex = OpenMutex();
        var owned = false;
        try
        {
            try { owned = mutex.WaitOne(TimeSpan.FromMinutes(2)); }
            catch (AbandonedMutexException) { owned = true; }
            if (!owned) throw new TimeoutException("Inna operacja IOT-Lockdown nadal trwa.");
            return action();
        }
        finally { if (owned) mutex.ReleaseMutex(); }
    }

    private static Mutex OpenMutex()
    {
        // Muteks utworzony przez strażnika (SYSTEM) bywa niedostępny dla okna administratora -
        // strażnik działa kilka sekund, więc wystarczy poczekać, aż go zwolni
        for (var attempt = 1; ; attempt++)
        {
            try { return new Mutex(false, @"Global\IOT-Lockdown-Engine"); }
            catch (UnauthorizedAccessException) when (attempt < 120) { Thread.Sleep(1000); }
        }
    }

    public static void Log(string message)
    {
        try
        {
            if (!Directory.Exists(Paths.InstallDir)) return;
            var file = new FileInfo(Paths.LogFile);
            if (file.Exists && file.Length > 1_000_000) file.Delete();
            File.AppendAllText(Paths.LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
