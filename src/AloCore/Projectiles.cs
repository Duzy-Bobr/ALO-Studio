using System.Text;
using System.Text.RegularExpressions;

namespace AloCore;

/// <summary>A projectile from the game's XML, with the names of everything that is drawn for it.</summary>
public sealed record ProjectileInfo(string Name, string Model, float Speed, bool DrawnByGame, IReadOnlyList<(string what, string particle, string? file)> Hits, string Source);

/// <summary>Reads projectiles, and the particle objects they explode into, from the mod's and the game's XML.</summary>
public static class ProjectileCatalog
{
    const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled;
    static readonly Regex Comments = new("<!--.*?-->", Opt);
    static readonly Regex Objects = new(@"<(Projectile|Particle)\s+Name\s*=\s*""([^""]+)""\s*>(.*?)</\1\s*>", Opt);
    static readonly Regex Tags = new(@"<(\w+)\s*>\s*([^<]*?)\s*</\1\s*>", Opt);

    static readonly (string tag, string what)[] HitTags =
    {
        ("Projectile_Object_Detonation_Particle", "hit"),
        ("Projectile_Object_Armor_Reduced_Detonation_Particle", "hit, weakened by armor"),
        ("Projectile_Absorbed_By_Shields_Particle", "hit on shields"),
        ("Projectile_Ground_Detonation_Particle", "hit on the ground"),
        ("Projectile_Lifetime_Detonation_Particle", "end of its range"),
    };

    sealed record Entry(string Name, bool Projectile, Dictionary<string, string> Tags, string Source);

    /// <summary>All projectiles, the mod's first. When a name is defined twice, the higher layer wins.</summary>
    public static List<ProjectileInfo> Load(TextureResolver files)
    {
        var entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        foreach (var layer in files.Layers.Where(l => l.DataFolder != null))
        {
            var xml = Path.Combine(layer.DataFolder!, "XML");
            if (Directory.Exists(xml))
                foreach (var f in Directory.EnumerateFiles(xml, "*.xml", SearchOption.AllDirectories))
                    try { Read(File.ReadAllBytes(f), $"{layer.Label}: {Path.GetRelativePath(layer.DataFolder!, f)}", entries); } catch (IOException) { }
            foreach (var meg in layer.Megs)
                foreach (var e in meg.Entries.Where(e => e.Name.EndsWith(".XML", StringComparison.OrdinalIgnoreCase)))
                    Read(meg.Read(e), $"{layer.Label}: {Path.GetFileName(meg.Path)}, {Path.GetFileName(e.Name.Replace('\\', '/'))}", entries);
        }

        string? Tag(Entry? e, string tag, int depth = 0)
        {
            if (e == null || depth > 20) return null;
            if (e.Tags.TryGetValue(tag, out var v)) return v.Length > 0 ? v : null; // an empty tag clears the inherited value
            return e.Tags.TryGetValue("Variant_Of_Existing_Type", out var parent) && !parent.Equals(e.Name, StringComparison.OrdinalIgnoreCase) ? Tag(entries.GetValueOrDefault(parent), tag, depth + 1) : null;
        }
        string? Model(Entry? e) => Tag(e, "Space_Model_Name") ?? Tag(e, "Land_Model_Name");

        return entries.Values.Where(e => e.Projectile).Select(e => new ProjectileInfo(
            e.Name, Model(e) ?? "",
            float.TryParse(Tag(e, "Max_Speed"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float speed) ? speed : 0,
            int.TryParse(Tag(e, "Projectile_Custom_Render"), out int render) && render != 0,
            HitTags.Select(h => (h.what, name: Tag(e, h.tag))).Where(h => h.name != null).Select(h => (h.what, h.name!, Model(entries.GetValueOrDefault(h.name!)))).ToList(),
            e.Source)).ToList();
    }

    static void Read(byte[] data, string source, Dictionary<string, Entry> into)
    {
        var text = data.Length > 1 && data[0] == 0xFF && data[1] == 0xFE ? Encoding.Unicode.GetString(data) : Bin.Latin1.GetString(data);
        if (!text.Contains("<Projectile", StringComparison.OrdinalIgnoreCase) && !text.Contains("<Particle", StringComparison.OrdinalIgnoreCase)) return;
        foreach (Match m in Objects.Matches(Comments.Replace(text, "")))
        {
            var name = m.Groups[2].Value.Trim();
            if (into.ContainsKey(name)) continue;
            var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match t in Tags.Matches(m.Groups[3].Value)) tags[t.Groups[1].Value] = t.Groups[2].Value;
            foreach (Match t in Regex.Matches(m.Groups[3].Value, @"<(\w+)\s*/>")) tags[t.Groups[1].Value] = "";
            into[name] = new Entry(name, m.Groups[1].Value.Equals("Projectile", StringComparison.OrdinalIgnoreCase), tags, source);
        }
    }
}
