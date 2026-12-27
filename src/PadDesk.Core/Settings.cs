using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PadDesk.Core;

public enum InterfaceLanguage { System, Chinese, English }

public sealed class Preferences
{
    public bool QuietStartup { get; set; } = true;
    public bool ShowManualStart { get; set; }
    public InterfaceLanguage Language { get; set; }
    public bool CloseToTray { get; set; } = true;
    public bool Tray { get; set; } = true;
    public bool RememberEnabled { get; set; } = true;
    public bool Enabled { get; set; } = true;
    public bool SayItCompatibility { get; set; } = true;
    public bool AutoReconnect { get; set; } = true;
    public bool ConnectionNotice { get; set; }
    public bool LowBatteryNotice { get; set; } = true;
    public bool TrayDetails { get; set; } = true;
    public ThemeMode Theme { get; set; }
    public bool AlwaysOnTop { get; set; }
    public bool RememberBounds { get; set; } = true;
    public bool VerboseLog { get; set; }
    public WindowPlacement? Placement { get; set; }
}
public sealed record WindowPlacement(double X, double Y, double Width, double Height, bool Maximized);
public sealed record Exchange(int Version, Profile Profile);

public sealed class Settings
{
    public int Version { get; set; } = 2;
    public Preferences General { get; set; } = new();
    public int Selected { get; set; }
    public List<Profile> Profiles { get; set; } = [new()];
    [JsonIgnore] public Profile Current => Profiles[Selected];

    public void Verify()
    {
        if (Version is not (1 or 2) || General is null || !Enum.IsDefined(General.Theme) || !Enum.IsDefined(General.Language) || Profiles is null
            || Profiles.Count is < 1 or > 64 || Selected < 0 || Selected >= Profiles.Count
            || Profiles.Any(p => p == null) ||
            Profiles.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Profiles.Count)
            throw new InvalidDataException("配置版本不匹配、方案名称重复或结构无效。");
        foreach (var profile in Profiles) profile.Verify();
    }

    public string UniqueName(string name)
    {
        name = name.Trim();
        if (name.Length > 36) name = name[..36];
        string candidate = name;
        for (int n = 2; Profiles.Any(p => string.Equals(p.Name, candidate, StringComparison.OrdinalIgnoreCase)); n++)
            candidate = $"{name} {n}";
        return candidate;
    }
}

public sealed class SettingsStore(string directory)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };
    public string FileName => Path.Combine(directory, "settings.json");
    public static Profile Clone(Profile p) => JsonSerializer.Deserialize<Profile>(JsonSerializer.SerializeToUtf8Bytes(p, Options), Options)!;

    static T Read<T>(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is < 2 or > 8_388_608) throw new InvalidDataException("文件为空或超过 8 MB。");
        using var doc = JsonDocument.Parse(stream);
        if (!doc.RootElement.TryGetProperty("Version", out var v) || v.GetInt32() is not (1 or 2))
            throw new InvalidDataException("配置文件版本无效。");
        return doc.Deserialize<T>(Options) ?? throw new InvalidDataException("配置文件内容为空。");
    }

    // Only migrate legacy profiles. Do not overwrite custom chords or restore
    // bindings intentionally removed in the current version.
    static void AddBrowserBindings(Profile p)
    {
        foreach (var binding in Profile.Defaults())
            if (binding.Target.FeatureGroup == Feature.BrowserTabs && p.Find(binding.Source) == null)
                p.Bindings.Add(binding);
    }
    public Settings Load(out string? warning)
    {
        warning = null;
        foreach (var path in new[] { FileName, FileName + ".bak" })
        {
            if (!File.Exists(path)) continue;
            try
            {
                var s = Read<Settings>(path);
                s.Verify();
                if (s.Version == 1)
                {
                    foreach (var p in s.Profiles) AddBrowserBindings(p);
                    s.Version = 2;
                }
                if (path != FileName) warning = "主配置不可用，已恢复上一次有效备份。";
                return s;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                or InvalidDataException or InvalidOperationException or FormatException)
            {
                warning = "配置文件损坏，已使用默认设置。";
                if (path == FileName)
                {
                    try { File.Move(path, path + ".invalid-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                }
            }
        }
        return new Settings();
    }

    static void Atomic<T>(string path, T data, bool backup)
    {
        string destination = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        string tmp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, data, Options);
                file.Flush(true);
            }
            if (backup && File.Exists(destination)) File.Replace(tmp, destination, destination + ".bak");
            else File.Move(tmp, destination, true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
    public void Save(Settings settings)
    {
        settings.Verify();
        Atomic(FileName, settings, true);
    }
    public static void Export(string path, Profile profile)
    {
        profile.Verify();
        Atomic(path, new Exchange(2, profile), false);
    }
    public static Profile Import(string path)
    {
        var payload = Read<Exchange>(path);
        if (payload.Profile == null) throw new InvalidDataException("请选择由 PadDesk 导出的方案文件。");
        payload.Profile.Verify();
        if (payload.Version == 1) AddBrowserBindings(payload.Profile);
        return payload.Profile;
    }
}

public enum CollisionChoice { Replace, Swap, Cancel }
public static class Remap
{
    public static void Apply(Profile profile, PadKey original, Mapping next, CollisionChoice choice)
    {
        if (choice == CollisionChoice.Cancel) return;
        if (!next.Target.ValidFor(next.Source)) throw new InvalidDataException("键位与动作类型不兼容。");
        var before = profile.Find(original);
        var other = next.Source == original ? null : profile.Find(next.Source);
        if (choice == CollisionChoice.Swap &&
            (other == null || before == null || !other.Target.ValidFor(original)))
            throw new InvalidOperationException("只能在两项兼容的绑定之间交换。");
        var list = profile.Bindings.Where(b => b.Source != original && b.Source != next.Source).ToList();
        if (choice == CollisionChoice.Swap) list.Add(other! with { Source = original });
        list.Add(next);
        profile.Bindings = list;
    }
}
