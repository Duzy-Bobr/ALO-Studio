using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace AloStudio;

/// <summary>User settings stored in %APPDATA%\AloStudio\settings.json.</summary>
public sealed class Settings
{
    public List<string> GameDataFolders { get; set; } = new();
    public List<string> RecentFiles { get; set; } = new();
    /// <summary>Parent mods per mod folder (Workshop IDs or folders), for submods that use their parent's textures.</summary>
    public Dictionary<string, List<string>> ModParents { get; set; } = new();

    public IEnumerable<string> ParentsOf(string modKey) =>
        ModParents.FirstOrDefault(p => string.Equals(p.Key.TrimEnd('\\'), modKey.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)).Value ?? new List<string>();

    public void SetParents(string modKey, List<string> parents)
    {
        foreach (var k in ModParents.Keys.Where(k => string.Equals(k.TrimEnd('\\'), modKey.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)).ToList())
            ModParents.Remove(k);
        if (parents.Count > 0) ModParents[modKey] = parents;
    }
    public sealed class TurretLink
    {
        public string Bone { get; set; } = "";
        public string File { get; set; } = "";
        public string? Source { get; set; }
    }
    /// <summary>Turrets placed on each model (by model path). The ALO format has no place for them.</summary>
    public Dictionary<string, List<TurretLink>> ModelTurrets { get; set; } = new();
    public string? LastTurretFolder { get; set; }
    public string? LastWeaponFolder { get; set; }
    public bool ShowTurrets { get; set; } = true;
    public bool ShowProxies { get; set; } = true;
    public bool ShowHiddenProxies { get; set; } = false;
    public bool ShowBones { get; set; } = true;
    public bool ShowBoneNames { get; set; } = false;
    public bool ShowHiddenMeshes { get; set; } = false;
    public bool ShowShadowMeshes { get; set; } = false;
    public bool ShowCollisionMeshes { get; set; } = false;
    public bool ShowGrid { get; set; } = true;
    public bool ShowHardpointAxes { get; set; } = true;
    public bool OnlyHardpointMarkers { get; set; } = false;
    public bool LocalAxes { get; set; } = false;
    public bool KeepChildrenInPlace { get; set; } = false;
    public string TeamColor { get; set; } = "#3C78FF";
    public List<string> RecentTeamColors { get; set; } = new();
    public bool ObjYUp { get; set; } = true;

    static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AloStudio");
    static string FilePath => Path.Combine(Dir, "settings.json");

    public static Settings Load()
    {
        Settings s;
        try { s = File.Exists(FilePath) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new() : new(); }
        catch { s = new(); }
        if (s.GameDataFolders.Count == 0) s.GameDataFolders = DetectGameDataFolders();
        s.GameDataFolders = ResolveFolders(s.GameDataFolders);
        return s;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    public void AddRecent(string path)
    {
        RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        RecentFiles.Insert(0, path);
        if (RecentFiles.Count > 12) RecentFiles.RemoveRange(12, RecentFiles.Count - 12);
        Save();
    }

    /// <summary>The folders that are searched for typed lines. Lines that lead nowhere stay as they are: a drive may just be unplugged.</summary>
    public static List<string> ResolveFolders(IEnumerable<string> lines) =>
        lines.SelectMany(l => AloCore.ModLayout.ExpandFolder(l) is { Count: > 0 } found ? found : new List<string> { l.Trim().Trim('"') })
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Finds the Forces of Corruption and Empire at War Data folders of a Steam install.</summary>
    public static List<string> DetectGameDataFolders()
    {
        var roots = new List<string>();
        try
        {
            if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) is string steam)
                roots.Add(Path.Combine(steam.Replace('/', '\\'), "steamapps", "common", "Star Wars Empire at War"));
        }
        catch { }
        roots.Add(@"C:\Program Files (x86)\Steam\steamapps\common\Star Wars Empire at War");
        roots.Add(@"C:\Program Files\Steam\steamapps\common\Star Wars Empire at War");

        var result = new List<string>();
        foreach (var r in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var sub in new[] { @"corruption\Data", @"GameData\Data" })
            {
                var p = Path.Combine(r, sub);
                if (Directory.Exists(p) && !result.Contains(p, StringComparer.OrdinalIgnoreCase)) result.Add(p);
            }
        }
        return result;
    }
}
