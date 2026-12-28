using System.Numerics;

namespace AloCore;

/// <summary>
/// An animation that belongs to the open model. Remembers which bone (by <see cref="Bone.Id"/>) each track drove
/// when it was loaded, so the file can be rewritten after bones are renamed, re-sorted, deleted or the model scaled.
/// Also remembers each driven bone's bind transform, so moving, rotating or scaling an animated bone (or reparenting
/// it) carries over into its tracks instead of the animation snapping the bone back in game.
/// Bones added since loading get a track that holds them still, because the game's animations carry one for every bone.
/// The rewrite always starts from the animation as loaded, so saving twice never applies a change twice.
/// </summary>
public sealed class LinkedAnimation
{
    public string Name { get; }            // display name, e.g. "_IDLE_00"
    public string Suffix { get; }          // file name part after the model name
    public string? FilePath { get; }       // null when it came from a MEG archive
    public AloAnimation Original { get; }
    readonly int?[] _trackBones;
    readonly HashSet<int> _bonesAtLoad;
    readonly Matrix4x4[] _trackBind; // bind transform (relative to parent) of each matched track's bone at load time

    public LinkedAnimation(string name, string suffix, string? filePath, AloAnimation anim, AloModel model)
    {
        Name = name;
        Suffix = suffix;
        FilePath = filePath;
        Original = anim;
        _bonesAtLoad = model.Bones.Select(b => b.Id).ToHashSet();
        _trackBones = new int?[anim.Tracks.Count];
        _trackBind = new Matrix4x4[anim.Tracks.Count];
        for (int i = 0; i < anim.Tracks.Count; i++)
        {
            var t = anim.Tracks[i];
            int b = t.BoneIndex;
            if (b < 0 || b >= model.Bones.Count || !string.Equals(model.Bones[b].Name, t.BoneName, StringComparison.OrdinalIgnoreCase))
                b = model.FindBone(t.BoneName);
            _trackBones[i] = b >= 0 ? model.Bones[b].Id : null;
            if (b >= 0) _trackBind[i] = model.Bones[b].Relative;
        }
    }

    public int UnmatchedTracks => _trackBones.Count(x => x == null);

    /// <summary>True when one of the tracks drives the bone with this <see cref="Bone.Id"/>.</summary>
    public bool Drives(int boneId) => _trackBones.Contains(boneId);

    /// <summary>The animation as it must be written for the model in its current state.</summary>
    public AloAnimation BuildFor(AloModel model, out List<string> notes)
    {
        notes = new List<string>();
        var a = Original.Clone();
        var byId = new Dictionary<int, int>();
        for (int i = 0; i < model.Bones.Count; i++) byId.TryAdd(model.Bones[i].Id, i);

        var keep = new List<AnimTrack>();
        var moved = new List<(int track, int bone, Matrix4x4 bind)>();
        for (int i = 0; i < a.Tracks.Count; i++)
        {
            var t = a.Tracks[i];
            if (_trackBones[i] is not int id) { keep.Add(t); continue; } // never matched: leave untouched
            if (!byId.TryGetValue(id, out int b)) { notes.Add($"dropped track of deleted bone {t.BoneName}"); continue; }
            if (!string.Equals(t.BoneName, model.Bones[b].Name, StringComparison.Ordinal)) t.BoneName = model.Bones[b].Name;
            if (t.BoneIndex != b) t.BoneIndex = b;
            moved.Add((keep.Count, b, _trackBind[i]));
            keep.Add(t);
        }
        a.Tracks = keep;
        float scale = model.AnimationScale;
        if (Math.Abs(scale - 1f) > 1e-6f) a.ScaleTranslations(scale);

        // bones whose bind transform changed since loading: carry the change into their tracks
        foreach (var (ti, b, bind) in moved)
        {
            var old = bind;
            old.M41 *= scale; old.M42 *= scale; old.M43 *= scale; // what Scale Model made of the original bind
            var now = model.Bones[b].Relative;
            if (NearlyEqual(old, now) || !Matrix4x4.Invert(old, out var inv)) continue;
            if (!a.Rebase(ti, inv * now, out bool approx))
                notes.Add($"could not carry the new transform of {model.Bones[b].Name} into its track");
            else
                notes.Add($"track of {model.Bones[b].Name} follows the bone's new transform" + (approx ? " (non-uniform scale, approximate)" : ""));
        }

        for (int b = 1; b < model.Bones.Count; b++)
        {
            var bone = model.Bones[b];
            if (_bonesAtLoad.Contains(bone.Id)) continue;
            if (AnimTrack.Constant(bone.Name, b, bone.Relative, a.Version) is not { } track)
            {
                notes.Add($"no track for new bone {bone.Name}: its transform is not a plain move, turn and scale");
                continue;
            }
            int at = a.Tracks.FindIndex(t => t.BoneIndex > b); // tracks are stored in bone order
            a.Tracks.Insert(at < 0 ? a.Tracks.Count : at, track);
            notes.Add($"added a track for new bone {bone.Name}");
        }
        return a;
    }

    /// <summary>
    /// Equal up to float noise relative to the matrix's size, so undo, re-sorting and Scale Model round trips do not
    /// count as a move (an unchanged bone must leave its track's bytes alone).
    /// </summary>
    static bool NearlyEqual(Matrix4x4 x, Matrix4x4 y)
    {
        float size = 1f;
        for (int i = 0; i < 4; i++)
            for (int j = 0; j < 4; j++) size = Math.Max(size, Math.Abs(x[i, j]));
        for (int i = 0; i < 4; i++)
            for (int j = 0; j < 4; j++)
                if (Math.Abs(x[i, j] - y[i, j]) > 1e-5f * size) return false;
        return true;
    }

    /// <summary>Loads the animations that sit next to a model file.</summary>
    public static List<LinkedAnimation> LoadFor(string modelPath, AloModel model, List<string> errors)
    {
        var list = new List<LinkedAnimation>();
        foreach (var f in AnimationFiles.FindFor(modelPath))
        {
            try
            {
                var suffix = AnimationFiles.Suffix(f, modelPath);
                list.Add(new LinkedAnimation(suffix.TrimStart('_'), suffix, f, AloAnimation.Load(f), model));
            }
            catch (Exception e) { errors.Add($"{Path.GetFileName(f)}: {e.Message}"); }
        }
        return list;
    }

    /// <summary>Loads a model's animations out of MEG archives (read-only sources).</summary>
    public static List<LinkedAnimation> LoadFromMegs(string modelEntryName, IEnumerable<MegArchive> megs, AloModel model)
    {
        var dir = Path.GetDirectoryName(modelEntryName) ?? "";
        var prefix = Path.Combine(dir, Path.GetFileNameWithoutExtension(modelEntryName) + "_");
        var list = new List<LinkedAnimation>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var archives = megs.Reverse().ToList();
        var known = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        bool IsModel(string name) => known.TryGetValue(name, out var is_) ? is_ : known[name] =
            archives.Any(g => g.Find(name + ".ALO") is { } e && !ParticleEffect.IsParticleFile(g.Read(e)));
        foreach (var meg in archives)
            foreach (var e in meg.Entries)
            {
                if (!e.Name.EndsWith(".ALA", StringComparison.OrdinalIgnoreCase) || !e.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    || AnimationFiles.BelongsToLonger(Path.ChangeExtension(e.Name, null), prefix[..^1], IsModel) || !seen.Add(e.Name)) continue;
                try
                {
                    var suffix = AnimationFiles.Suffix(e.Name, modelEntryName);
                    list.Add(new LinkedAnimation(suffix.TrimStart('_'), suffix, null, AloAnimation.Load(meg.Read(e)), model));
                }
                catch { }
            }
        return list.OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Writes the linked animations for a model saved at <paramref name="modelPath"/>. Animations are written as
    /// MODEL + suffix + .ALA next to the model; existing files are only touched when their content changes
    /// (a one-time .bak is kept). Returns the files written.
    /// </summary>
    public static List<string> SaveAll(IEnumerable<LinkedAnimation> anims, AloModel model, string modelPath, List<string> notes)
    {
        var written = new List<string>();
        var dir = Path.GetDirectoryName(Path.GetFullPath(modelPath))!;
        var baseName = Path.GetFileNameWithoutExtension(modelPath);
        foreach (var la in anims)
        {
            var target = Path.Combine(dir, baseName + la.Suffix + ".ALA");
            if (la.FilePath != null && string.Equals(Path.GetFullPath(la.FilePath), target, StringComparison.OrdinalIgnoreCase))
                target = la.FilePath; // keep the original spelling
            var bytes = la.BuildFor(model, out var n).Save();
            notes.AddRange(n.Select(x => $"{Path.GetFileName(target)}: {x}"));
            if (File.Exists(target))
            {
                if (File.ReadAllBytes(target).AsSpan().SequenceEqual(bytes)) continue;
                var bak = target + ".bak";
                if (!File.Exists(bak)) File.Copy(target, bak);
            }
            var tmp = target + ".tmp";
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, target, true);
            written.Add(target);
        }
        return written;
    }
}
