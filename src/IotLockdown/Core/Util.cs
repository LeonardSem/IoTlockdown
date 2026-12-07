using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace IotLockdown.Core;

public static class Paths
{
    public static readonly string InstallDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "IOT-Lockdown");

    public static string ConfigFile => Path.Combine(InstallDir, "config.json");
    public static string PrevConfigFile => Path.Combine(InstallDir, "config.previous.json");
    public static string StateFile => Path.Combine(InstallDir, "state.json");
    public static string FwBackup => Path.Combine(InstallDir, "firewall-original.wfw");
    public static string PendingFile => Path.Combine(InstallDir, "pending.json");
    public static string SnapshotFile => Path.Combine(InstallDir, "rules.snapshot.json");
    public static string LogFile => Path.Combine(InstallDir, "iot-lockdown.log");
    public static string InstalledExe => Path.Combine(InstallDir, "IotLockdown.exe");
    public static string ModeFile => Path.Combine(InstallDir, "mode.txt");
    public static string LastGoodConfigFile => Path.Combine(InstallDir, "config.lastgood.json");
    public static string WarningsFile => Path.Combine(InstallDir, "warnings.txt");
}

public static class Files
{
    /// <summary>Zapis przez plik tymczasowy - zanik zasilania nie zostawia pliku uciętego w połowie.</summary>
    public static void WriteAtomic(string path, string content)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, content);
        File.Move(temp, path, true);
    }
}

public static class Native
{
    /// <summary>Uruchamia program systemowy bez okna; zwraca kod wyjścia i połączone wyjście.</summary>
    public static (int Code, string Output) Run(string file, string args, Encoding? encoding = null)
    {
        var (code, stdout, stderr) = Exec(file, args, encoding);
        return (code, stdout + stderr);
    }

    private static (int Code, string StdOut, string StdErr) Exec(string file, string args, Encoding? encoding)
    {
        var psi = new ProcessStartInfo(file, args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        if (encoding != null) psi.StandardOutputEncoding = psi.StandardErrorEncoding = encoding;
        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"Nie można uruchomić {file}");
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        p.WaitForExit();
        return (p.ExitCode, stdout.Result, stderr.Result);
    }

    /// <summary>Polecenie PowerShell przekazane jako -EncodedCommand (bezpieczne dla polskich znaków w nazwach kart).</summary>
    /// <remarks>
    /// Zwracane jest samo wyjście standardowe: PowerShell wypisuje na stderr komunikaty postępu i błędy
    /// w formacie CLIXML, które nie mogą trafić do danych (np. listy nazw kart). Treść błędu przechwytuje catch.
    /// </remarks>
    public static (int Code, string Output) PowerShell(string command)
    {
        var script = "$ProgressPreference='SilentlyContinue'; [Console]::OutputEncoding=[Text.Encoding]::UTF8; " +
                     "$ErrorActionPreference='Stop'; try { " + command + " } catch { $_.Exception.Message; exit 1 }";
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var (code, stdout, _) = Exec("powershell.exe",
            $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}", Encoding.UTF8);
        return (code, stdout);
    }
}

public static class NetworkInfo
{
    public static NetState Read()
    {
        var dns = new List<string>();
        var dhcp = false;
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            var props = nic.GetIPProperties();
            // Karty bez bramy (wirtualne, Wi-Fi Direct) nie mają znaczenia dla DNS/DHCP
            if (!props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork)) continue;
            foreach (var a in props.DnsAddresses)
                if (a.AddressFamily == AddressFamily.InterNetwork && !dns.Contains(a.ToString()))
                    dns.Add(a.ToString());
            try { dhcp |= props.GetIPv4Properties().IsDhcpEnabled; } catch (NetworkInformationException) { }
        }
        return new NetState(dns, dhcp);
    }

    public static HashSet<string> LocalAddresses()
    {
        var set = new HashSet<string>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            foreach (var u in nic.GetIPProperties().UnicastAddresses)
                set.Add(u.Address.ToString());
        return set;
    }

    /// <summary>Adres prywatny, link-local, multicast lub rozgłoszeniowy - ruch, który nie wychodzi do internetu.</summary>
    public static bool IsLan(string address)
    {
        if (!IPAddress.TryParse(address, out var ip)) return false;
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return ip.IsIPv6LinkLocal || ip.IsIPv6Multicast || ip.IsIPv6SiteLocal || IPAddress.IsLoopback(ip)
                   || (ip.GetAddressBytes()[0] & 0xFE) == 0xFC;
        var b = ip.GetAddressBytes();
        return b[0] == 10 || b[0] == 127
               || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
               || (b[0] == 192 && b[1] == 168)
               || (b[0] == 169 && b[1] == 254)
               || b[0] >= 224;
    }
}

public static class Password
{
    private const int Iterations = 100_000;

    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    /// <summary>Czy zapis ma postać tworzoną przez <see cref="Hash"/>.</summary>
    public static bool IsValidHash(string stored)
    {
        var parts = stored.Split('$');
        if (parts.Length != 4 || parts[0] != "pbkdf2") return false;
        if (!int.TryParse(parts[1], out var iterations) || iterations < 1 || iterations > 10_000_000) return false;
        try { return Convert.FromBase64String(parts[2]).Length >= 8 && Convert.FromBase64String(parts[3]).Length >= 16; }
        catch (FormatException) { return false; }
    }

    public static bool Verify(string password, string? stored)
    {
        var parts = (stored ?? "").Split('$');
        if (parts.Length != 4 || parts[0] != "pbkdf2" || !int.TryParse(parts[1], out var iterations)) return false;
        try
        {
            var salt = Convert.FromBase64String(parts[2]);
            var expected = Convert.FromBase64String(parts[3]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException) { return false; }
    }
}
