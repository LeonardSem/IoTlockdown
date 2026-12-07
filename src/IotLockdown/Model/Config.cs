using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace IotLockdown.Model;

public enum RuleScope { Internet, Lan, Address }

public enum RuleProto { Both, Tcp, Udp }

public sealed class ProgramRule
{
    public bool Enabled { get; set; } = true;
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public RuleScope Scope { get; set; } = RuleScope.Internet;
    /// <summary>Adresy zdalne dla zasięgu Address (po przecinku).</summary>
    public string Addresses { get; set; } = "";
    public RuleProto Protocol { get; set; } = RuleProto.Both;
    /// <summary>Porty dla zasięgu Lan/Address; puste = wszystkie.</summary>
    public string Ports { get; set; } = "";
    public bool Inbound { get; set; }

    public ProgramRule Clone() => (ProgramRule)MemberwiseClone();
}

public sealed class AddressRule
{
    public bool Enabled { get; set; } = true;
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public RuleProto Protocol { get; set; } = RuleProto.Tcp;
    public string Ports { get; set; } = "";
    public bool Inbound { get; set; }

    public AddressRule Clone() => (AddressRule)MemberwiseClone();
}

public sealed class AppSettings
{
    public bool AllowNtp { get; set; } = true;
    public bool AllowPing { get; set; }
    /// <summary>true = Windows Update wyłączone; false = dozwolone mimo blokady (svchost, TCP 80/443).</summary>
    public bool BlockUpdates { get; set; } = true;
    public string? PasswordHash { get; set; }
}

public sealed class Config
{
    public List<ProgramRule> Programs { get; set; } = new();
    public List<AddressRule> Addresses { get; set; } = new();
    public AppSettings Settings { get; set; } = new();

    private static readonly JsonSerializerOptions JsonOpt = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOpt);

    public static Config FromJson(string json) =>
        JsonSerializer.Deserialize<Config>(json, JsonOpt) ?? new Config();

    public static Config Load(string path) =>
        File.Exists(path) ? FromJson(File.ReadAllText(path)) : new Config();

    /// <summary>Wczytuje plik, a gdy go brak lub jest uszkodzony - kopię. null = żaden nie jest czytelny.</summary>
    public static Config? LoadWithFallback(string path, string fallback, out bool usedFallback)
    {
        usedFallback = false;
        foreach (var candidate in new[] { path, fallback })
        {
            try
            {
                if (!File.Exists(candidate)) continue;
                usedFallback = candidate == fallback;
                return FromJson(File.ReadAllText(candidate));
            }
            catch (Exception ex) when (ex is JsonException or IOException) { }
        }
        usedFallback = false;
        return null;
    }

    public void Save(string path) => IotLockdown.Core.Files.WriteAtomic(path, ToJson());
}

public static class InputCheck
{
    /// <summary>Lista portów: "80", "80,443", "7000-7010". Pusty tekst jest poprawny (wszystkie porty).</summary>
    public static bool Ports(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return true;
        foreach (var part in text.Split(','))
        {
            var range = part.Trim().Split('-');
            if (range.Length is < 1 or > 2) return false;
            var nums = new List<int>();
            foreach (var r in range)
            {
                if (!int.TryParse(r.Trim(), out var n) || n < 1 || n > 65535) return false;
                nums.Add(n);
            }
            if (nums.Count == 2 && nums[0] > nums[1]) return false;
        }
        return true;
    }

    /// <summary>Lista adresów: IP, IP/prefiks albo zakres IP-IP, po przecinku. Pusty tekst jest błędem.</summary>
    public static bool Addresses(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        foreach (var part in text.Split(','))
        {
            var p = part.Trim();
            if (p.Contains('/'))
            {
                var s = p.Split('/');
                if (s.Length != 2 || !IPAddress.TryParse(s[0], out var ip)) return false;
                var max = ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128;
                if (!int.TryParse(s[1], out var prefix) || prefix < 0 || prefix > max) return false;
            }
            else if (p.Contains('-'))
            {
                var s = p.Split('-');
                if (s.Length != 2 || !IPAddress.TryParse(s[0].Trim(), out _) || !IPAddress.TryParse(s[1].Trim(), out _)) return false;
            }
            else if (!IPAddress.TryParse(p, out _)) return false;
        }
        return true;
    }

    public static string Normalize(string? list) =>
        string.Join(",", (list ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => x.Replace(" ", "")));
}
