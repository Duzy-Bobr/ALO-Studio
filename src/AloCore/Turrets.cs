using System.Text.RegularExpressions;

namespace AloCore;

/// <summary>A turret model as loaded from disk or a MEG archive. Never modified, so attachments and undo snapshots share it.</summary>
public sealed class TurretSource
{
    public required string FileName { get; init; }
    /// <summary>File on disk, or null when it came from a MEG archive.</summary>
    public string? Path { get; init; }
    public required byte[] Bytes { get; init; }
    public required AloModel Model { get; init; }
    /// <summary>The turret's own animations: file name part after the model name (e.g. "_IDLE_00.ALA") and content.</summary>
    public IReadOnlyList<(string suffix, byte[] data)> Animations { get; init; } = Array.Empty<(string, byte[])>();

    public string? TurretBone { get; private init; }
    public string? BarrelBone { get; private init; }
    public IReadOnlyList<string> FireBones { get; private init; } = Array.Empty<string>();

    public static TurretSource Load(string path)
    {
        var stem = System.IO.Path.GetFileNameWithoutExtension(path);
        var anims = Directory.EnumerateFiles(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!, stem + "_*.ala")
            .Select(f => (System.IO.Path.GetFileName(f)[stem.Length..], File.ReadAllBytes(f))).ToList();
        return Create(System.IO.Path.GetFileName(path), System.IO.Path.GetFullPath(path), File.ReadAllBytes(path), anims);
    }

    public static TurretSource Load(MegArchive meg, MegArchive.Entry entry)
    {
        var stem = entry.Name[..^System.IO.Path.GetExtension(entry.Name).Length];
        var anims = meg.Entries.Where(e => e.Name.StartsWith(stem + "_", StringComparison.OrdinalIgnoreCase) && e.Name.EndsWith(".ALA", StringComparison.OrdinalIgnoreCase))
            .Select(e => (e.Name[stem.Length..], meg.Read(e))).ToList();
        return Create(System.IO.Path.GetFileName(entry.Name), null, meg.Read(entry), anims);
    }

    static TurretSource Create(string fileName, string? path, byte[] bytes, IReadOnlyList<(string, byte[])> anims)
    {
        var m = AloFile.Load(bytes);
        string? Pick(string exact)
        {
            // helpers such as Turret_Shadow or Barrel_Lights contain the word too: exact name first, then the topmost bone
            int i = m.FindBone(exact);
            if (i < 0) i = m.Bones.FindIndex(b => b.Name.Contains(exact, StringComparison.OrdinalIgnoreCase)
                                               && !Regex.IsMatch(b.Name, "shadow|light|coll", RegexOptions.IgnoreCase));
            return i >= 0 ? m.Bones[i].Name : null;
        }
        return new TurretSource
        {
            FileName = fileName, Path = path, Bytes = bytes, Model = m, Animations = anims,
            TurretBone = Pick("Turret"),
            BarrelBone = Pick("Barrel"),
            FireBones = m.Bones.Select(b => b.Name)
                .Where(n => n.StartsWith("FP", StringComparison.OrdinalIgnoreCase) || n.Contains("MUZZLE", StringComparison.OrdinalIgnoreCase) || n.Contains("FIRE", StringComparison.OrdinalIgnoreCase))
                .OrderBy(n => n, Turrets.NaturalOrder).ToList(),
        };
    }
}

/// <summary>A turret placed on a bone. <see cref="FileName"/> is this hardpoint's own copy (Model_To_Attach).</summary>
public sealed record TurretAttachment(int BoneId, TurretSource Source, string FileName);

/// <summary>
/// Turrets that hardpoints attach to a model (Model_To_Attach on Attachment_Bone). They are separate files, so the ALO
/// itself does not store them. Every hardpoint needs its own file name; the content may be identical.
/// </summary>
public static class Turrets
{
    public static readonly IComparer<string> NaturalOrder = Comparer<string>.Create((a, b) =>
        string.Compare(Pad(a), Pad(b), StringComparison.OrdinalIgnoreCase));
    static string Pad(string s) => Regex.Replace(s, @"\d+", m => m.Value.PadLeft(10, '0'));

    public static TurretAttachment? On(AloModel m, int bone) =>
        bone >= 0 && bone < m.Bones.Count ? m.Turrets.FirstOrDefault(t => t.BoneId == m.Bones[bone].Id) : null;

    /// <summary>Attachments whose bone still exists, with the bone's current index.</summary>
    public static IEnumerable<(int bone, TurretAttachment turret)> Placed(AloModel m)
    {
        foreach (var t in m.Turrets)
        {
            int i = m.Bones.FindIndex(b => b.Id == t.BoneId);
            if (i >= 0) yield return (i, t);
        }
    }

    public static void Set(AloModel m, int bone, TurretSource source, string fileName)
    {
        Remove(m, bone);
        m.Turrets.Add(new TurretAttachment(m.Bones[bone].Id, source, fileName));
    }

    public static void Remove(AloModel m, int bone) => m.Turrets.RemoveAll(t => t.BoneId == m.Bones[bone].Id);

    /// <summary>Bones worth offering for turrets, without fire points and helpers. Mods name mounts freely (HP_TL01, TLT_01, TURRET2).</summary>
    public static bool IsLikelyMount(AloModel m, int bone)
    {
        var n = m.Bones[bone].Name;
        if (Regex.IsMatch(n, "EMITDAMAGE|SHADOW|LIGHT|COLL|BLAST|_FB|_FP|MUZZLE|FIRE", RegexOptions.IgnoreCase)) return On(m, bone) != null;
        return On(m, bone) != null || Regex.IsMatch(n, "^HP_|^TLT?_?\\d|TURRET", RegexOptions.IgnoreCase);
    }

    // ================================================================ names

    /// <summary>"Ship_Turret_01.ALO" -> "Ship_Turret".</summary>
    public static string StemOf(string fileName)
    {
        var name = Path.GetFileNameWithoutExtension(fileName);
        var stem = Regex.Replace(name, @"[_\- ]?\d+$", "");
        return stem.Length > 0 ? stem : name;
    }

    /// <summary>The first free STEM_NN.alo that <paramref name="taken"/> does not claim.</summary>
    public static string NextName(string stem, Func<string, bool> taken)
    {
        for (int i = 1; ; i++)
        {
            var n = $"{stem}_{i:00}.alo";
            if (!taken(n)) return n;
        }
    }

    public static bool IsValidFileName(string name) =>
        name.EndsWith(".alo", StringComparison.OrdinalIgnoreCase) && name.Length > 4 && name.Trim() == name
        && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    /// <summary>
    /// Puts <paramref name="source"/> on several bones, each with its own numbered file name. Names used by other bones, and
    /// files in <paramref name="folder"/> with different content, are skipped.
    /// </summary>
    public static void Attach(AloModel m, IEnumerable<int> bones, TurretSource source, string stem, string? folder)
    {
        var list = bones.Distinct().OrderBy(b => m.Bones[b].Name, NaturalOrder).ToList();
        foreach (int b in list) Remove(m, b);
        foreach (int b in list)
            Set(m, b, source, NextName(stem, n => IsUsed(m, n) || (folder != null && StateOf(source, n, folder) == FileState.Different)));
    }

    public static bool IsUsed(AloModel m, string fileName) =>
        Placed(m).Any(p => p.turret.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase));

    // ================================================================ files

    public enum FileState { Missing, Same, Different }

    public static FileState StateOf(TurretSource source, string fileName, string folder)
    {
        var info = new FileInfo(Path.Combine(folder, fileName));
        if (!info.Exists) return FileState.Missing;
        return info.Length == source.Bytes.Length && File.ReadAllBytes(info.FullName).AsSpan().SequenceEqual(source.Bytes) ? FileState.Same : FileState.Different;
    }

    /// <summary>Reasons the files cannot be created: invalid names, or one name on several hardpoints.</summary>
    public static List<string> Problems(AloModel m)
    {
        var placed = Placed(m).ToList();
        var problems = placed.Where(p => !IsValidFileName(p.turret.FileName))
            .Select(p => $"{m.Bones[p.bone].Name}: \"{p.turret.FileName}\" is not a valid .alo file name.").ToList();
        problems.AddRange(placed.GroupBy(p => p.turret.FileName, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)
            .Select(g => $"{g.Key} is used by {string.Join(", ", g.Select(p => m.Bones[p.bone].Name))}. Every hardpoint needs its own file."));
        return problems;
    }

    /// <summary>
    /// Writes each hardpoint's turret file, and copies of the turret's animations under the new name, into <paramref name="folder"/>.
    /// Files that already match are left alone; replaced files keep a one-time .bak. Returns the paths written.
    /// </summary>
    public static List<string> CreateFiles(AloModel m, string folder)
    {
        if (Problems(m) is { Count: > 0 } problems) throw new InvalidOperationException(string.Join("\n", problems));
        var written = new List<string>();
        void Write(string path, byte[] data)
        {
            if (File.Exists(path))
            {
                if (File.ReadAllBytes(path).AsSpan().SequenceEqual(data)) return;
                if (!File.Exists(path + ".bak")) File.Copy(path, path + ".bak");
            }
            File.WriteAllBytes(path + ".tmp", data);
            File.Move(path + ".tmp", path, true);
            written.Add(path);
        }
        foreach (var (_, t) in Placed(m).ToList())
        {
            Write(Path.Combine(folder, t.FileName), t.Source.Bytes);
            foreach (var (suffix, data) in t.Source.Animations)
                Write(Path.Combine(folder, Path.GetFileNameWithoutExtension(t.FileName) + suffix), data);
        }
        return written;
    }

    /// <summary>Existing files that <see cref="CreateFiles"/> would replace with different content.</summary>
    public static List<string> WouldReplace(AloModel m, string folder) =>
        Placed(m).SelectMany(p => p.turret.Source.Animations.Select(a => (name: Path.GetFileNameWithoutExtension(p.turret.FileName) + a.suffix, a.data))
                .Prepend((name: p.turret.FileName, data: p.turret.Source.Bytes)))
            .Where(f => File.Exists(Path.Combine(folder, f.name)) && !File.ReadAllBytes(Path.Combine(folder, f.name)).AsSpan().SequenceEqual(f.data))
            .Select(f => f.name).ToList();

    // ================================================================ hardpoint XML

    /// <summary>
    /// Attachment_Bone / Model_To_Attach pairs of a hardpoint file. Matched as text because the game accepts files that
    /// strict XML parsers reject (mixed tag case, "--" inside comments).
    /// </summary>
    public static List<(string hardpoint, string bone, string model)> ReadHardpoints(string xml)
    {
        const RegexOptions o = RegexOptions.IgnoreCase | RegexOptions.Singleline;
        xml = Regex.Replace(xml, "<!--.*?-->", "", RegexOptions.Singleline);
        string Tag(string body, string tag) => Regex.Match(body, $@"<{tag}\s*>([^<]*)<", o).Groups[1].Value.Trim();
        return Regex.Matches(xml, @"<HardPoint\s+Name\s*=\s*""([^""]*)""\s*>(.*?)</HardPoint\s*>", o)
            .Select(h => (h.Groups[1].Value.Trim(), Tag(h.Groups[2].Value, "Attachment_Bone"), Tag(h.Groups[2].Value, "Model_To_Attach")))
            .Where(h => h.Item2.Length > 0 && h.Item3.Length > 0).ToList();
    }

    /// <summary>Loads a model by file name the way the game finds it: loose files first, then MEG archives, layer by layer.</summary>
    public static TurretSource? Find(string fileName, string? modelFolder, TextureResolver search)
    {
        fileName = Path.GetFileName(fileName.Replace('/', '\\'));
        if (modelFolder != null && File.Exists(Path.Combine(modelFolder, fileName))) return TurretSource.Load(Path.Combine(modelFolder, fileName));
        foreach (var layer in search.Layers)
        {
            if (layer.DataFolder != null && Path.Combine(layer.DataFolder, "Art", "Models", fileName) is var p && File.Exists(p)) return TurretSource.Load(p);
            foreach (var meg in layer.Megs)
                if (meg.Find(@"DATA\ART\MODELS\" + fileName.ToUpperInvariant()) is { } e) return TurretSource.Load(meg, e);
        }
        return null;
    }
}
