using System.Text.Json;
using System.Text.Json.Serialization;
using IotLockdown.Model;

namespace IotLockdown.Core;

/// <summary>Program z importowanego pliku, którego nie ma na tym komputerze - wymaga decyzji.</summary>
public sealed class MissingProgram
{
    public MissingProgram(ProgramRule rule) => Rule = rule;

    public ProgramRule Rule { get; }
    /// <summary>Wskazana nowa lokalizacja.</summary>
    public string? NewPath { get; set; }
    /// <summary>true = nie importować tego wpisu.</summary>
    public bool Ignore { get; set; }
    public bool Decided => Ignore || NewPath != null;
}

public sealed class ImportPlan
{
    public ImportPlan(Config config, Func<string, bool> exists)
    {
        Config = config;
        Missing = config.Programs.Where(p => !exists(p.Path)).Select(p => new MissingProgram(p)).ToList();
    }

    public Config Config { get; }
    public IReadOnlyList<MissingProgram> Missing { get; }
    public bool Ready => Missing.All(m => m.Decided);

    /// <summary>Konfiguracja po decyzjach: poprawione ścieżki, bez pominiętych wpisów.</summary>
    public Config Resolve()
    {
        if (!Ready) throw new InvalidOperationException("Nie wszystkie brakujące programy mają decyzję.");
        var result = Config.FromJson(Config.ToJson());
        result.Programs.Clear();
        foreach (var program in Config.Programs)
        {
            var missing = Missing.FirstOrDefault(m => ReferenceEquals(m.Rule, program));
            if (missing?.Ignore == true) continue;
            var copy = program.Clone();
            if (missing?.NewPath != null) copy.Path = missing.NewPath;
            result.Programs.Add(copy);
        }
        return result;
    }
}

/// <summary>Plik ustawień do przenoszenia między komputerami.</summary>
public static class ConfigTransfer
{
    private const string Format = "IotLockdown";
    private const int Version = 1;

    private sealed class ExportFile
    {
        public string? Format { get; set; }
        public int Version { get; set; }
        public List<ProgramRule>? Programs { get; set; }
        public List<AddressRule>? Addresses { get; set; }
        public AppSettings? Settings { get; set; }
    }

    private static readonly JsonSerializerOptions JsonOpt = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Zmienne zapisywane w pliku zamiast folderów, które różnią się między komputerami.</summary>
    private static (string Variable, string Folder)[] Folders() =>
        new[] { "LOCALAPPDATA", "APPDATA", "USERPROFILE", "ProgramFiles(x86)", "ProgramFiles", "ProgramData", "SystemRoot" }
            .Select(v => (v, Environment.GetEnvironmentVariable(v) ?? ""))
            .Where(x => x.Item2.Length > 0)
            .ToArray();

    /// <summary>Zastępuje początek ścieżki zmienną; wygrywa najdłuższy pasujący folder.</summary>
    public static string CollapsePath(string path, IEnumerable<(string Variable, string Folder)> folders)
    {
        foreach (var (variable, folder) in folders.OrderByDescending(f => f.Folder.Length))
        {
            var prefix = folder.TrimEnd('\\') + "\\";
            if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return $"%{variable}%\\{path[prefix.Length..]}";
        }
        return path;
    }

    public static string Export(Config cfg, bool includePassword)
    {
        var copy = Config.FromJson(cfg.ToJson());
        var folders = Folders();
        foreach (var p in copy.Programs) p.Path = CollapsePath(p.Path, folders);
        if (!includePassword) copy.Settings.PasswordHash = null;
        return JsonSerializer.Serialize(new ExportFile
        {
            Format = Format, Version = Version,
            Programs = copy.Programs, Addresses = copy.Addresses, Settings = copy.Settings,
        }, JsonOpt);
    }

    /// <summary>Wczytuje i sprawdza cały plik. Jakikolwiek błąd = null i lista powodów.</summary>
    public static Config? Parse(string json, out List<string> errors)
    {
        errors = new List<string>();
        ExportFile? file;
        try { file = JsonSerializer.Deserialize<ExportFile>(json, JsonOpt); }
        catch (JsonException ex)
        {
            errors.Add($"Plik jest uszkodzony: {ex.Message}");
            return null;
        }
        if (file?.Format != Format || file.Programs == null || file.Addresses == null || file.Settings == null)
        {
            errors.Add("To nie jest plik ustawień IOT-Lockdown.");
            return null;
        }
        if (file.Version != Version)
        {
            errors.Add($"Nieobsługiwana wersja pliku ({file.Version}).");
            return null;
        }

        foreach (var p in file.Programs)
        {
            if (p?.Path == null || p.Name == null || p.Addresses == null || p.Ports == null)
            {
                errors.Add("Niekompletny wpis programu.");
                continue;
            }
            p.Path = Environment.ExpandEnvironmentVariables(p.Path);
            var error = InputCheck.ProgramError(p.Path)
                        ?? InputCheck.NameError(p.Name)
                        ?? (!Enum.IsDefined(p.Scope) || !Enum.IsDefined(p.Protocol) ? "nieznany zasięg lub protokół" : null)
                        ?? (p.Scope == RuleScope.Address && !InputCheck.Addresses(p.Addresses) ? "niepoprawny adres" : null)
                        ?? (!InputCheck.Ports(p.Ports) ? "niepoprawne porty" : null);
            if (error != null) errors.Add($"Program \"{p.Name}\" ({p.Path}): {error}");
        }

        foreach (var a in file.Addresses)
        {
            if (a?.Name == null || a.Address == null || a.Ports == null)
            {
                errors.Add("Niekompletny wpis adresu.");
                continue;
            }
            var error = (a.Name.Trim().Length == 0 ? "brak nazwy" : null)
                        ?? InputCheck.NameError(a.Name)
                        ?? (!Enum.IsDefined(a.Protocol) ? "nieznany protokół" : null)
                        ?? (!InputCheck.Addresses(a.Address) ? "niepoprawny adres" : null)
                        ?? (!InputCheck.Ports(a.Ports) ? "niepoprawne porty" : null);
            if (error != null) errors.Add($"Adres \"{a.Name}\" ({a.Address}): {error}");
        }

        // Uszkodzony skrót hasła zamknąłby dostęp do programu
        if (file.Settings.PasswordHash != null && !Password.IsValidHash(file.Settings.PasswordHash))
            errors.Add("Niepoprawny zapis hasła.");

        return errors.Count > 0
            ? null
            : new Config { Programs = file.Programs, Addresses = file.Addresses, Settings = file.Settings };
    }
}
