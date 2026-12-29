using System.Text.Json;

namespace AloCore;

/// <summary>
/// Works out which Data folders the game would search for a model: the model's own mod, the mods it builds on
/// (submods use textures and models of their parent mod), then the base game.
/// Parent mods come from the mod's modinfo.json "dependencies" and from a list the user maintains.
/// A parent reference is a Steam Workshop ID, a mod folder, a Data folder, or a path relative to the game's Mods folder.
/// </summary>
public static class ModLayout
{
    /// <summary>The Data folder that contains the model (any depth below it), or null for loose files.</summary>
    public static string? FindDataFolder(string? modelPath)
    {
        if (modelPath == null) return null;
        var dir = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(modelPath))!);
        for (var d = dir; d != null; d = d.Parent)
            if (d.Name.Equals("Data", StringComparison.OrdinalIgnoreCase)) return d.FullName;
        return null;
    }

    static bool IsDataFolder(string folder) => Path.GetFileName(folder.TrimEnd('\\', '/')).Equals("Data", StringComparison.OrdinalIgnoreCase);

    /// <summary>The mod folder (parent of Data) used as the key for the user's parent list, or null for a plain texture folder.</summary>
    public static string? ModRootOf(string? dataFolder) => dataFolder == null || !IsDataFolder(dataFolder) ? null : Directory.GetParent(dataFolder)?.FullName;

    /// <summary>
    /// The folders to search for a line the user typed: the Data folder of a mod or game, both Data folders of a whole
    /// Empire at War install, or the folder itself when it just holds textures. Empty when the folder does not exist.
    /// </summary>
    public static List<string> ExpandFolder(string line)
    {
        var folder = line.Trim().Trim('"').Trim();
        if (folder.Length == 0 || !Path.IsPathRooted(folder) || !Directory.Exists(folder)) return new();
        if (DataIn(folder) is { } data) return new() { data };
        var games = new[] { "corruption", "GameData" }.Select(g => Path.Combine(folder, g)).Where(Directory.Exists).Select(DataIn).OfType<string>().ToList();
        return games.Count > 0 ? games : new() { folder };
    }

    public static string DisplayName(string dataFolder)
    {
        var root = ModRootOf(dataFolder) ?? dataFolder;
        var name = ReadModInfoName(root);
        var folder = Path.GetFileName(root.TrimEnd('\\', '/'));
        if (name != null) return name == folder ? name : $"{name} ({folder})";
        // base game: ...\corruption\Data or ...\GameData\Data
        if (folder.Equals("corruption", StringComparison.OrdinalIgnoreCase)) return "Forces of Corruption";
        if (folder.Equals("GameData", StringComparison.OrdinalIgnoreCase)) return "Empire at War";
        return folder;
    }

    /// <summary>
    /// Data folders in search order: the model's mod, its parents (depth first, each parent before its own parents),
    /// then the game folders. Folders that do not exist are skipped.
    /// </summary>
    public static List<string> SearchOrder(IEnumerable<string> start, Func<string, IEnumerable<string>> userParents, IReadOnlyList<string> gameDataFolders)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in gameDataFolders) seen.Add(Normalize(g)); // game folders go last, never as a "parent"

        void Visit(string data, int depth)
        {
            if (depth > 8 || !Directory.Exists(data) || !seen.Add(Normalize(data))) return;
            result.Add(data);
            var root = ModRootOf(data);
            if (root == null) return;
            foreach (var reference in userParents(root).Concat(ModInfoDependencies(root)))
                if (Resolve(reference, gameDataFolders) is { } parent) Visit(parent, depth + 1);
        }

        foreach (var s in start) Visit(s, 0);
        foreach (var g in gameDataFolders)
            if (Directory.Exists(g) && !result.Contains(g, StringComparer.OrdinalIgnoreCase)) result.Add(g);
        return result;
    }

    /// <summary>Turns a parent reference into a Data folder (or a plain texture folder), or null when it cannot be found.</summary>
    public static string? Resolve(string reference, IReadOnlyList<string> gameDataFolders)
    {
        reference = reference.Trim().Trim('"');
        if (reference.Length == 0) return null;

        if (reference.All(char.IsDigit))
        {
            foreach (var ws in WorkshopFolders(gameDataFolders))
                if (DataIn(Path.Combine(ws, reference)) is { } d) return d;
            return null;
        }

        if (Path.IsPathRooted(reference)) return ExpandFolder(reference).FirstOrDefault();

        // relative: Mods\Name (game folder based) or just Name
        foreach (var g in gameDataFolders)
        {
            var game = Directory.GetParent(g)?.FullName;
            if (game == null) continue;
            foreach (var candidate in new[] { Path.Combine(game, reference), Path.Combine(game, "Mods", reference) })
                if (DataIn(candidate) is { } d) return d;
        }
        return null;
    }

    static string? DataIn(string folder)
    {
        if (!Directory.Exists(folder)) return null;
        if (IsDataFolder(folder)) return folder;
        var data = Directory.EnumerateDirectories(folder).FirstOrDefault(d => Path.GetFileName(d).Equals("Data", StringComparison.OrdinalIgnoreCase));
        return data;
    }

    /// <summary>Steam Workshop content folders for EaW (app 32470) next to the configured game installs.</summary>
    public static IEnumerable<string> WorkshopFolders(IReadOnlyList<string> gameDataFolders)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in gameDataFolders)
        {
            for (var d = new DirectoryInfo(g); d != null; d = d.Parent)
            {
                if (!d.Name.Equals("steamapps", StringComparison.OrdinalIgnoreCase)) continue;
                var ws = Path.Combine(d.FullName, "workshop", "content", "32470");
                if (Directory.Exists(ws) && seen.Add(ws)) yield return ws;
                break;
            }
        }
    }

    /// <summary>Every installed mod: Steam Workshop items and folders under the games' Mods folders.</summary>
    public static IEnumerable<string> InstalledMods(IReadOnlyList<string> gameDataFolders)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var roots = WorkshopFolders(gameDataFolders).ToList();
        foreach (var g in gameDataFolders)
            if (Directory.GetParent(g)?.FullName is { } game) roots.Add(Path.Combine(game, "Mods"));
        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;
            foreach (var mod in Directory.EnumerateDirectories(root))
                if (DataIn(mod) is { } d && seen.Add(Normalize(d))) yield return d;
        }
    }

    /// <summary>Reads "dependencies" from modinfo.json (and modinfo-*.json variants) in a mod folder.</summary>
    public static List<string> ModInfoDependencies(string modRoot)
    {
        var result = new List<string>();
        foreach (var file in ModInfoFiles(modRoot))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                if (!doc.RootElement.TryGetProperty("dependencies", out var deps) || deps.ValueKind != JsonValueKind.Array) continue;
                foreach (var dep in deps.EnumerateArray())
                {
                    if (dep.ValueKind != JsonValueKind.Object) continue; // the first entry may be a resolve-layout string
                    if (dep.TryGetProperty("identifier", out var id) && id.ValueKind == JsonValueKind.String && id.GetString() is { Length: > 0 } s)
                        result.Add(s);
                }
            }
            catch { }
        }
        return result;
    }

    static string? ReadModInfoName(string modRoot)
    {
        foreach (var file in ModInfoFiles(modRoot))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                if (doc.RootElement.TryGetProperty("name", out var n) && n.GetString() is { Length: > 0 } s) return s;
            }
            catch { }
        }
        return null;
    }

    static IEnumerable<string> ModInfoFiles(string modRoot)
    {
        if (!Directory.Exists(modRoot)) return Array.Empty<string>();
        return Directory.EnumerateFiles(modRoot, "modinfo*.json").OrderBy(f => f.Length);
    }

    /// <summary>Key under which the user's parent list is stored: the mod folder, or the model's folder for loose files.</summary>
    public static string? ParentKeyFor(string? modelPath)
    {
        if (modelPath == null) return null;
        return ModRootOf(FindDataFolder(modelPath)) ?? Path.GetDirectoryName(Path.GetFullPath(modelPath));
    }

    /// <summary>The shortest reference to a mod's Data folder: its Workshop ID, or the mod folder path.</summary>
    public static string ReferenceFor(string dataFolder)
    {
        var root = ModRootOf(dataFolder) ?? dataFolder;
        var name = Path.GetFileName(root);
        var parent = Path.GetFileName(Path.GetDirectoryName(root) ?? "");
        return parent == "32470" && name.All(char.IsDigit) ? name : root;
    }

    /// <summary>
    /// Looks through all installed mods for the given missing textures and returns the fewest mods that cover them,
    /// best first, with the textures each one adds.
    /// </summary>
    public static List<(string dataFolder, List<string> textures)> SuggestParents(IReadOnlyCollection<string> missing,
        IReadOnlyList<string> gameDataFolders, IEnumerable<string> exclude)
    {
        var skip = new HashSet<string>(exclude.Select(Normalize), StringComparer.OrdinalIgnoreCase);
        var coverage = new List<(string data, HashSet<string> has)>();
        foreach (var data in InstalledMods(gameDataFolders))
        {
            if (skip.Contains(Normalize(data))) continue;
            var layer = TextureResolver.CreateLayer(data);
            var has = missing.Where(t => TextureResolver.LayerHas(layer, t)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (has.Count > 0) coverage.Add((data, has));
        }

        var left = new HashSet<string>(missing, StringComparer.OrdinalIgnoreCase);
        var result = new List<(string, List<string>)>();
        while (left.Count > 0)
        {
            var best = coverage.Select(c => (c.data, hits: c.has.Where(left.Contains).ToList())).OrderByDescending(c => c.hits.Count).FirstOrDefault();
            if (best.data == null || best.hits.Count == 0) break;
            result.Add((best.data, best.hits));
            left.ExceptWith(best.hits);
        }
        return result;
    }

    static string Normalize(string p) => Path.GetFullPath(p).TrimEnd('\\', '/');
}
