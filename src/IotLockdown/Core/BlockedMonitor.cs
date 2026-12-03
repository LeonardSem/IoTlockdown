using System.Collections.Concurrent;
using System.Diagnostics.Eventing.Reader;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;

namespace IotLockdown.Core;

public sealed class BlockedEntry
{
    public string Program { get; init; } = "";
    public bool Inbound { get; init; }
    public int Protocol { get; init; }
    /// <summary>Port istotny dla reguły: zdalny przy ruchu wychodzącym, lokalny przy przychodzącym.</summary>
    public string Port { get; init; } = "";
    public string RemoteAddress { get; init; } = "";
    public int Count;
    public DateTime Last;

    public string Key => $"{Program}|{Inbound}|{Protocol}|{Port}|{RemoteAddress}";
    public string ProtocolName => Protocol switch { 6 => "TCP", 17 => "UDP", 1 => "ICMP", 58 => "ICMPv6", _ => Protocol.ToString() };
    public bool IsLan => NetworkInfo.IsLan(RemoteAddress);
    public bool HasProgramFile => Program.Length > 2 && Program[1] == ':';
}

/// <summary>
/// Zablokowane połączenia ze zdarzeń zabezpieczeń Windows: 5157 (połączenie zablokowane, ze ścieżką programu)
/// i 5152 (odrzucony pakiet). Na czas działania włącza audyt niepowodzeń platformy filtrowania i przywraca go przy zamknięciu.
/// </summary>
public sealed class BlockedMonitor : IDisposable
{
    private const int MaxEntries = 3000;
    private static readonly string[] AuditGuids =
    {
        "{0CCE9226-69AE-11D9-BED3-505054503030}", // Filtering Platform Connection
        "{0CCE9225-69AE-11D9-BED3-505054503030}", // Filtering Platform Packet Drop
    };
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/win/2004/08/events/event";

    private readonly ConcurrentDictionary<string, BlockedEntry> _entries = new();
    private readonly List<string> _auditToRestore = new();
    private readonly List<(string Device, string Drive)> _devices = new();
    private HashSet<string> _localAddresses = new();
    private EventLogWatcher? _watcher;

    public ICollection<BlockedEntry> Entries => _entries.Values;

    public void Clear() => _entries.Clear();

    public void Start()
    {
        foreach (var guid in AuditGuids)
        {
            var (_, current) = Native.Run("auditpol.exe", $"/get /subcategory:{guid} /r");
            if (current.Contains("Failure", StringComparison.OrdinalIgnoreCase)) continue;
            var (code, output) = Native.Run("auditpol.exe", $"/set /subcategory:{guid} /failure:enable");
            if (code != 0) throw new InvalidOperationException($"Nie udało się włączyć audytu zapory: {output.Trim()}");
            _auditToRestore.Add(guid);
        }

        foreach (var drive in DriveInfo.GetDrives())
        {
            var letter = drive.Name.TrimEnd('\\');
            var buffer = new StringBuilder(512);
            if (QueryDosDevice(letter, buffer, buffer.Capacity) != 0)
                _devices.Add((buffer.ToString(), letter));
        }
        _localAddresses = NetworkInfo.LocalAddresses();

        var query = new EventLogQuery("Security", PathType.LogName, "*[System[(EventID=5157 or EventID=5152)]]");
        _watcher = new EventLogWatcher(query);
        _watcher.EventRecordWritten += OnEvent;
        _watcher.Enabled = true;
    }

    private void OnEvent(object? sender, EventRecordWrittenEventArgs e)
    {
        if (e.EventRecord == null) return;
        try
        {
            using var record = e.EventRecord;
            var data = XDocument.Parse(record.ToXml()).Descendants(Ns + "Data")
                .Where(d => d.Attribute("Name") != null)
                .ToDictionary(d => d.Attribute("Name")!.Value, d => d.Value);

            string Get(string name) => data.TryGetValue(name, out var v) ? v : "";

            var inbound = Get("Direction") == "%%14592";
            // W 5157 adres źródłowy jest zawsze lokalny, w 5152 to faktyczny nadawca pakietu - rozpoznajemy po adresach kart
            var sourceIsLocal = _localAddresses.Contains(Get("SourceAddress")) || (!inbound && !_localAddresses.Contains(Get("DestAddress")));
            var remote = sourceIsLocal ? Get("DestAddress") : Get("SourceAddress");
            var localPort = sourceIsLocal ? Get("SourcePort") : Get("DestPort");
            var remotePort = sourceIsLocal ? Get("DestPort") : Get("SourcePort");
            int.TryParse(Get("Protocol"), out var protocol);

            var entry = new BlockedEntry
            {
                Program = ToDrivePath(Get("Application")),
                Inbound = inbound,
                Protocol = protocol,
                Port = inbound ? localPort : remotePort,
                RemoteAddress = remote,
            };
            if (_entries.Count >= MaxEntries && !_entries.ContainsKey(entry.Key)) return;
            var stored = _entries.GetOrAdd(entry.Key, entry);
            Interlocked.Increment(ref stored.Count);
            stored.Last = record.TimeCreated ?? DateTime.Now;
        }
        catch (Exception ex) when (ex is EventLogException or System.Xml.XmlException or ArgumentException) { }
    }

    /// <summary>\device\harddiskvolume3\program files\x.exe -> C:\program files\x.exe</summary>
    private string ToDrivePath(string application)
    {
        if (string.IsNullOrEmpty(application) || application == "-") return "(brak programu)";
        foreach (var (device, drive) in _devices)
            if (application.StartsWith(device + "\\", StringComparison.OrdinalIgnoreCase))
                return drive + application[device.Length..];
        return application;
    }

    public void Dispose()
    {
        if (_watcher != null)
        {
            _watcher.Enabled = false;
            _watcher.Dispose();
            _watcher = null;
        }
        foreach (var guid in _auditToRestore)
            Native.Run("auditpol.exe", $"/set /subcategory:{guid} /failure:disable");
        _auditToRestore.Clear();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint QueryDosDevice(string deviceName, StringBuilder targetPath, int max);
}
