using System.Numerics;
using System.Text.RegularExpressions;

namespace AloCore;

/// <summary>A model that weapon meshes are taken from. Never modified.</summary>
public sealed class WeaponSource
{
    public required string FileName { get; init; }
    public required AloModel Model { get; init; }

    public static WeaponSource Load(string path) => new() { FileName = Path.GetFileName(path), Model = AloFile.Load(path) };

    public static WeaponSource Load(MegArchive meg, MegArchive.Entry entry) =>
        new() { FileName = Path.GetFileName(entry.Name), Model = AloFile.Load(meg.Read(entry)) };

    static readonly Regex WeaponName = new("gun|rifle|weapon|blaster|cannon|launcher|pistol|carbine|sniper|saber|hilt|barrel", RegexOptions.IgnoreCase);

    static bool IsHelper(Mesh mesh) => mesh.Hidden || mesh.SubMeshes.Any(s => Regex.IsMatch(s.Shader, "Shadow|Collision", RegexOptions.IgnoreCase));

    /// <summary>
    /// Meshes that look like the weapon: everything visible in a weapon-only model, otherwise meshes that ride at most
    /// two bones and are named like a weapon (a trooper's own name often contains one too, but his body rides many bones).
    /// </summary>
    public List<Mesh> LikelyMeshes()
    {
        var shown = Model.Meshes.Where(m => !IsHelper(m)).ToList();
        if (!shown.Any(m => m.SubMeshes.Any(s => s.IsSkinned))) return shown;
        return shown.Where(m => WeaponName.IsMatch(m.Name) && WeaponSwap.BonesOf(m).Count <= 2).ToList();
    }

    /// <summary>
    /// The bone whose frame becomes the weapon's own: for a weapon carried by a figure the bone most of it rides on,
    /// for a weapon-only model the root, since those are modelled around their attachment point.
    /// </summary>
    public int GripFor(IReadOnlyCollection<Mesh> meshes)
    {
        if (!Model.Meshes.Any(m => m.SubMeshes.Any(s => s.IsSkinned))) return 0;
        var use = new Dictionary<int, int>();
        foreach (var m in meshes)
            foreach (var (bone, n) in WeaponSwap.BonesOf(m)) use[bone] = use.GetValueOrDefault(bone) + n;
        return use.Count > 0 ? use.MaxBy(u => u.Value).Key : 0;
    }

    /// <summary>The donor's muzzle or fire bone, or -1.</summary>
    public int MuzzleBone()
    {
        int Find(string pattern) => Model.Bones.FindIndex(b => Regex.IsMatch(b.Name, pattern, RegexOptions.IgnoreCase) && !Regex.IsMatch(b.Name, "flash|shadow", RegexOptions.IgnoreCase));
        return Find("^Muzzle") is var m && m >= 0 ? m : Find("^F[BP]_?\\d");
    }
}

/// <summary>
/// Puts weapon meshes of one model on a bone of another. While the user adjusts it, the weapon hangs on a temporary bone
/// (<see cref="HolderName"/>), so moving, undo and the preview work as for any bone. <see cref="Apply"/> bakes the
/// placement into the vertices, attaches the meshes to the target bone and leaves only the muzzle bone behind.
/// </summary>
public static class WeaponSwap
{
    public const string HolderName = "WEAPON_PLACEMENT";
    public const string DefaultMuzzle = "MuzzleA_00";

    public static int Holder(AloModel m) => m.FindBone(HolderName);
    public static bool IsPending(AloModel m) => Holder(m) >= 0;

    /// <summary>The muzzle bone of the weapon being placed, or -1.</summary>
    public static int PendingMuzzle(AloModel m) => Holder(m) is var h && h >= 0 ? m.Children(h).FirstOrDefault(-1) : -1;

    /// <summary>The bones a mesh rides on, with the number of vertices on each. RSkin shaders use the first bone of a vertex only.</summary>
    public static Dictionary<int, int> BonesOf(Mesh mesh)
    {
        var use = new Dictionary<int, int>();
        foreach (var s in mesh.SubMeshes)
        {
            if (!s.IsSkinned) { use[Math.Max(0, mesh.Bone)] = use.GetValueOrDefault(Math.Max(0, mesh.Bone)) + s.Vertices.Length; continue; }
            foreach (var g in s.Vertices.GroupBy(v => v.Bone0))
                if (g.Key < s.SkinMap!.Count) use[s.SkinMap[(int)g.Key]] = use.GetValueOrDefault(s.SkinMap[(int)g.Key]) + g.Count();
        }
        return use;
    }

    /// <summary>A copy of a donor mesh in the frame of the grip bone (bind pose), without skin data.</summary>
    public static Mesh ToRigid(AloModel donor, Mesh mesh, int grip)
    {
        var abs = donor.ComputeAbsoluteTransforms();
        if (!Matrix4x4.Invert(abs[grip], out var toGrip)) throw new InvalidOperationException($"Bone {donor.Bones[grip].Name} is flattened and cannot be used as the grip.");
        var copy = mesh.Clone();
        bool skinned = copy.SubMeshes.Any(s => s.IsSkinned);
        foreach (var s in copy.SubMeshes)
        {
            if (!s.IsSkinned) continue;
            s.SkinMap = null;
            for (int i = 0; i < s.Vertices.Length; i++)
                s.Vertices[i].Bone0 = s.Vertices[i].Bone1 = s.Vertices[i].Bone2 = s.Vertices[i].Bone3 = 0;
            (s.Shader, s.VertexFormat) = ShaderLibrary.RigidCounterpart(s.Shader, s.VertexFormat);
        }
        // skinned vertices are stored in model space, rigid ones relative to their bone
        var place = skinned || mesh.Bone < 0 ? Matrix4x4.Identity : abs[mesh.Bone];
        Editing.TransformGeometry(copy, place * toGrip);
        return copy;
    }

    /// <summary>Where the muzzle goes when the donor has no muzzle bone: the far end of the longest axis, +X pointing away from the grip.</summary>
    static Matrix4x4 GuessMuzzle(IEnumerable<Mesh> rigid)
    {
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (var m in rigid.Where(m => m.VertexCount > 0)) { min = Vector3.Min(min, m.BoundsMin); max = Vector3.Max(max, m.BoundsMax); }
        if (min.X > max.X) return Matrix4x4.Identity;
        var size = max - min;
        int axis = size.X >= size.Y && size.X >= size.Z ? 0 : size.Y >= size.Z ? 1 : 2;
        bool positive = MathF.Abs(max[axis]) >= MathF.Abs(min[axis]);
        var tip = (min + max) / 2;
        tip[axis] = positive ? max[axis] : min[axis];
        var x = Vector3.Zero;
        x[axis] = positive ? 1 : -1;
        var z = axis == 2 ? Vector3.UnitY : Vector3.UnitZ;
        var y = Vector3.Cross(z, x);
        return new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, tip.X, tip.Y, tip.Z, 1);
    }

    /// <summary>The weapon as <see cref="Place"/> adds it, in the frame of the target bone at scale 1, with the muzzle's transform.</summary>
    public static (List<Mesh> meshes, Matrix4x4 muzzle) Extract(WeaponSource donor, IReadOnlyList<Mesh> meshes, int grip, int muzzle)
    {
        var rigid = meshes.Select(x => ToRigid(donor.Model, x, grip)).ToList();
        if (muzzle < 0) return (rigid, GuessMuzzle(rigid));
        Matrix4x4.Invert(donor.Model.AbsoluteTransform(grip), out var toGrip);
        return (rigid, donor.Model.AbsoluteTransform(muzzle) * toGrip);
    }

    /// <summary>
    /// Removes <paramref name="remove"/> from the model and hangs the donor's meshes on a temporary bone below
    /// <paramref name="target"/>. A <paramref name="muzzle"/> of -1 guesses the muzzle from the weapon's shape.
    /// </summary>
    public static void Place(AloModel m, WeaponSource donor, IReadOnlyList<Mesh> meshes, int grip, int muzzle, int target, float scale, IEnumerable<SceneObject> remove)
    {
        if (IsPending(m)) throw new InvalidOperationException("Another weapon is still being placed. Apply it first.");
        if (meshes.Count == 0) throw new InvalidOperationException("Choose at least one weapon mesh.");
        var (rigid, aim) = Extract(donor, meshes, grip, muzzle);

        // bones stay: XML and animations may refer to them
        foreach (var o in remove.ToList()) Editing.DeleteObject(m, o, deleteBoneIfUnused: false);
        int holder = Editing.AddBone(m, target, HolderName, Matrix4x4.CreateScale(scale));
        Editing.AddBone(m, holder, DefaultMuzzle, aim);
        foreach (var mesh in rigid)
        {
            mesh.Name = Editing.UniqueObjectName(m, mesh.Name);
            mesh.Bone = holder;
            m.Objects.Add(mesh);
        }
    }

    public static float Scale(AloModel m) =>
        Holder(m) is var h && h >= 0 && m.Bones[h].Relative is var r ? new Vector3(r.M11, r.M12, r.M13).Length() : 1;

    /// <summary>Sets a uniform scale and keeps the weapon's position and rotation.</summary>
    public static void SetScale(AloModel m, float scale)
    {
        if (Holder(m) is var h && h >= 0) m.Bones[h].Relative = Matrix4x4.CreateScale(scale) * Unscaled(m.Bones[h].Relative);
    }

    static Matrix4x4 Unscaled(Matrix4x4 t)
    {
        if (!Matrix4x4.Decompose(t, out _, out var q, out var p)) throw new InvalidOperationException("The weapon's transform is not a plain move, turn and scale.");
        return Matrix4x4.CreateFromQuaternion(q) * Matrix4x4.CreateTranslation(p);
    }

    /// <summary>
    /// Finishes the placement. An existing bone called <paramref name="muzzleName"/> is replaced: its children, meshes and
    /// proxies move to the new muzzle and keep their place relative to it.
    /// </summary>
    public static void Apply(AloModel m, string muzzleName)
    {
        int holder = Holder(m);
        if (holder < 0) throw new InvalidOperationException("No weapon is being placed.");
        muzzleName = muzzleName.Trim();
        if (muzzleName.Length == 0) throw new InvalidOperationException("Enter a name for the muzzle bone.");
        var muzzle = PendingMuzzle(m) is var mi && mi >= 0 ? m.Bones[mi] : null;
        var old = m.FindBone(muzzleName) is var oi && oi >= 0 && m.Bones[oi] != muzzle ? m.Bones[oi] : null;
        if (old != null && muzzle != null && (oi == 0 || oi == holder || m.IsAncestor(oi, holder)))
            throw new InvalidOperationException($"The weapon hangs below {old.Name}, so that bone cannot be replaced. Choose another muzzle name.");

        var children = m.Children(holder).Select(i => m.Bones[i]).ToList();
        Editing.DeleteBone(m, holder); // moves the vertices and child bones into the target bone's frame
        foreach (var b in children) b.Relative = Unscaled(b.Relative);
        if (muzzle == null) return;

        if (old != null)
        {
            int from = m.Bones.IndexOf(old), to = m.Bones.IndexOf(muzzle);
            foreach (int c in m.Children(from).ToList()) m.Bones[c].Parent = to;
            foreach (var o in m.Objects.Where(o => o.Bone == from)) o.Bone = to;
            foreach (var p in m.Proxies.Where(p => p.Bone == from)) p.Bone = to;
            Editing.DeleteBone(m, from);
        }
        muzzle.Name = muzzleName;
        Editing.SortBonesTopologically(m);
    }

    /// <summary>Things worth knowing before the meshes are used.</summary>
    public static List<string> Notes(WeaponSource donor, IReadOnlyCollection<Mesh> meshes, int grip, int muzzle)
    {
        var d = donor.Model;
        var notes = new List<string>();
        foreach (var mesh in meshes)
        {
            var other = BonesOf(mesh).Keys.Where(b => b != grip).ToList();
            var foreign = other.Where(b => !d.IsAncestor(grip, b) && mesh.SubMeshes.Any(s => s.IsSkinned)).ToList();
            if (foreign.Count > 0) notes.Add($"{mesh.Name} also rides {string.Join(", ", foreign.Take(4).Select(b => d.Bones[b].Name))}: it may contain more than the weapon.");
            else if (other.Count > 0 && mesh.SubMeshes.Any(s => s.IsSkinned)) notes.Add($"{mesh.Name} moves on its own bone in {donor.FileName}; here it will be fixed to the weapon.");
        }
        foreach (var s in meshes.SelectMany(x => x.SubMeshes).Where(s => s.IsSkinned).Select(s => ShaderLibrary.RigidCounterpart(s.Shader, s.VertexFormat).shader).Distinct(StringComparer.OrdinalIgnoreCase))
            if (ShaderLibrary.Find(s) == null) notes.Add($"{s} is not a stock shader. Check that your mod has it.");
        if (muzzle < 0) notes.Add("No muzzle bone chosen: it is placed at the far end of the weapon. Check that its arrow points where the weapon fires.");
        return notes;
    }
}
