using System.Numerics;

namespace AloCore;

/// <summary>
/// One bone track of an animation. The 0x1003 mini chunks are kept as-is (lossless); the
/// interesting ones are exposed as properties.
///   4 name, 5 bone index, 10 (unknown), 6 translation offset, 7 translation scale,
///   8 scale offset, 9 scale scale, v2 only: 14/15/16 data index (in shorts, 0xFFFF = none), 17 default rotation.
/// </summary>
public sealed class AnimTrack
{
    public List<MiniChunk> Minis = new();
    /// <summary>v1 per-track data chunks (0x1004 translation, 0x1005 scale, 0x1006 rotation) and 0x1007 visibility / 0x1008.</summary>
    public List<ChunkNode> Chunks = new();

    MiniChunk? M(byte t) => Minis.FirstOrDefault(m => m.Type == t);

    public string BoneName
    {
        get => M(4) is { } m ? Bin.Str(m.Data) : "";
        set { if (M(4) is { } m) m.Data = Bin.StrBytes(value, m.Data); }
    }

    public int BoneIndex
    {
        get => M(5) is { } m ? Bin.I32(m.Data, 0) : -1;
        set { if (M(5) is { } m) Bin.PutI32(m.Data, 0, value); }
    }

    public Vector3 TransOffset { get => V(6); set => SetV(6, value); }
    public Vector3 TransScale { get => V(7); set => SetV(7, value); }
    public Vector3 ScaleOffset { get => V(8); set => SetV(8, value); }
    public Vector3 ScaleScale { get => V(9); set => SetV(9, value); }

    Vector3 V(byte t) => M(t) is { Data.Length: >= 12 } m ? Bin.V3(m.Data, 0) : Vector3.Zero;
    void SetV(byte t, Vector3 v) { if (M(t) is { Data.Length: >= 12 } m) Bin.PutV3(m.Data, 0, v); }

    public int Index(byte t) => M(t) is { Data.Length: >= 2 } m ? BitConverter.ToUInt16(m.Data, 0) : 0xFFFF;

    public Quaternion DefaultRotation =>
        M(17) is { Data.Length: >= 8 } m ? AloAnimation.UnpackQuat(m.Data, 0) :
        Chunks.FirstOrDefault(c => c.Type == 0x1006 && c.Data.Length == 8) is { } c ? AloAnimation.UnpackQuat(c.Data, 0) : Quaternion.Identity;

    /// <summary>
    /// A track that holds a bone still at <paramref name="relative"/>, laid out like the other tracks of a v1 or v2 file.
    /// Returns null when the transform is not a scale/rotation/translation.
    /// </summary>
    public static AnimTrack? Constant(string bone, int index, Matrix4x4 relative, int version)
    {
        if (!Matrix4x4.Decompose(relative, out var scale, out var rotation, out var translation)) return null;
        var rot = AloAnimation.PackQuat(rotation);
        var t = new AnimTrack();
        void Add(byte type, byte[] data) => t.Minis.Add(new MiniChunk(type, data));
        Add(4, Bin.StrBytes(bone));
        Add(5, Bin.U32Bytes((uint)index));
        Add(10, Bin.U32Bytes(1)); // meaning unknown; shipped tracks have 0 or 1, and 1 works in game
        Add(6, Bin.V3Bytes(translation));
        Add(7, new byte[12]);
        Add(8, Bin.V3Bytes(scale));
        Add(9, new byte[12]);
        if (version == 2)
        {
            for (byte type = 14; type <= 16; type++) Add(type, new byte[] { 0xFF, 0xFF });
            Add(17, rot);
        }
        else t.Chunks.Add(new ChunkNode(0x1006, rot));
        return t;
    }

    public AnimTrack Clone() => new()
    {
        Minis = Minis.Select(m => new MiniChunk(m.Type, (byte[])m.Data.Clone())).ToList(),
        Chunks = Chunks.Select(c => c.Clone()).ToList(),
    };
}

/// <summary>An Alamo animation (.ALA). Reads both format versions and writes them back unchanged unless edited.</summary>
public sealed class AloAnimation
{
    public List<MiniChunk> InfoMinis = new();
    public List<AnimTrack> Tracks = new();
    /// <summary>Top-level chunks other than info and tracks (v2 shared data: 0x100A translation, 0x1009 rotation), in file order.</summary>
    public List<ChunkNode> DataChunks = new();

    MiniChunk? Info(byte t) => InfoMinis.FirstOrDefault(m => m.Type == t);

    /// <summary>Frames as stored. The last frame repeats the first so the animation loops.</summary>
    public int StoredFrames => Info(1) is { } m ? Bin.I32(m.Data, 0) : 0;
    public float Fps => Info(2) is { } m ? Bin.F32(m.Data, 0) : 30f;
    public int Version => Info(11) != null ? 2 : 1;
    public int FrameCount => Math.Max(1, StoredFrames - 1);
    public float Duration => FrameCount / Math.Max(1e-3f, Fps);

    int Block(byte t, int perItem) => Info(t) is { } m ? Bin.I32(m.Data, 0) / perItem : Tracks.Count;

    // ---------------------------------------------------------------- IO

    public static AloAnimation Load(string path) => Load(File.ReadAllBytes(path));

    public static AloAnimation Load(byte[] data)
    {
        var top = ChunkNode.ParseAll(data);
        if (top.Count != 1 || top[0].Type != 0x1000) throw new InvalidDataException("Not an Alamo animation.");
        var a = new AloAnimation();
        foreach (var c in top[0].Children)
        {
            if (c.Type == 0x1001) a.InfoMinis = MiniChunk.Parse(c.Data);
            else if (c.Type == 0x1002)
            {
                var t = new AnimTrack();
                foreach (var k in c.Children)
                {
                    if (k.Type == 0x1003) t.Minis = MiniChunk.Parse(k.Data);
                    else t.Chunks.Add(k);
                }
                a.Tracks.Add(t);
            }
            else a.DataChunks.Add(c);
        }
        return a;
    }

    public byte[] Save()
    {
        var info = InfoMinis.Select(m => new MiniChunk(m.Type, (byte[])m.Data.Clone())).ToList();
        if (info.FirstOrDefault(m => m.Type == 3) is { } n) Bin.PutI32(n.Data, 0, Tracks.Count);
        var root = new ChunkNode(0x1000, new[] { new ChunkNode(0x1001, MiniChunk.Build(info)) });
        foreach (var t in Tracks)
        {
            var tn = new ChunkNode(0x1002, new[] { new ChunkNode(0x1003, MiniChunk.Build(t.Minis)) });
            tn.Children.AddRange(t.Chunks);
            root.Children.Add(tn);
        }
        root.Children.AddRange(DataChunks);
        return ChunkNode.Serialize(new[] { root });
    }

    public AloAnimation Clone() => new()
    {
        InfoMinis = InfoMinis.Select(m => new MiniChunk(m.Type, (byte[])m.Data.Clone())).ToList(),
        Tracks = Tracks.Select(t => t.Clone()).ToList(),
        DataChunks = DataChunks.Select(c => c.Clone()).ToList(),
    };

    // ---------------------------------------------------------------- decoding

    internal static Quaternion UnpackQuat(byte[] d, int o) => new(
        BitConverter.ToInt16(d, o) / 32767f, BitConverter.ToInt16(d, o + 2) / 32767f,
        BitConverter.ToInt16(d, o + 4) / 32767f, BitConverter.ToInt16(d, o + 6) / 32767f);

    static Vector3 UnpackVec(byte[] d, int o) => new(BitConverter.ToUInt16(d, o), BitConverter.ToUInt16(d, o + 2), BitConverter.ToUInt16(d, o + 4));

    public struct Key
    {
        public Vector3 Translation, Scale;
        public Quaternion Rotation;
        public bool Visible;
        public Matrix4x4 Matrix => Matrix4x4.CreateScale(Scale) * Matrix4x4.CreateFromQuaternion(Rotation) * Matrix4x4.CreateTranslation(Translation);
    }

    /// <summary>Decodes every track into per-frame keys (relative to the parent bone): [track][storedFrame].</summary>
    public Key[][] Decode()
    {
        int frames = Math.Max(1, StoredFrames);
        var trans = DataChunks.FirstOrDefault(c => c.Type == 0x100A)?.Data;
        var rot = DataChunks.FirstOrDefault(c => c.Type == 0x1009)?.Data;
        int transBlock = Block(12, 3), rotBlock = Block(11, 4);
        var result = new Key[Tracks.Count][];

        for (int ti = 0; ti < Tracks.Count; ti++)
        {
            var t = Tracks[ti];
            var keys = new Key[frames];
            Vector3 ot = t.TransOffset, st = t.TransScale, os = t.ScaleOffset, ss = t.ScaleScale;
            var defRot = t.DefaultRotation;
            int it = t.Index(14), isc = t.Index(15), ir = t.Index(16);
            byte[]? tData = null, sData = null, rData = null, vis = null;
            foreach (var c in t.Chunks)
            {
                if (c.Type == 0x1004) tData = c.Data;
                else if (c.Type == 0x1005) sData = c.Data;
                else if (c.Type == 0x1006 && c.Data.Length > 8) rData = c.Data;
                else if (c.Type == 0x1007) vis = c.Data;
            }

            for (int f = 0; f < frames; f++)
            {
                var k = new Key { Translation = ot, Scale = os, Rotation = defRot, Visible = true };
                if (Version == 2)
                {
                    if (it != 0xFFFF && trans != null && (f * transBlock + it / 3) * 6 + 6 <= trans.Length)
                        k.Translation = ot + UnpackVec(trans, (f * transBlock + it / 3) * 6) * st;
                    if (ir != 0xFFFF && rot != null && (f * rotBlock + ir / 4) * 8 + 8 <= rot.Length)
                        k.Rotation = UnpackQuat(rot, (f * rotBlock + ir / 4) * 8);
                }
                else
                {
                    if (tData != null && f * 6 + 6 <= tData.Length) k.Translation = ot + UnpackVec(tData, f * 6) * st;
                    if (sData != null && f * 6 + 6 <= sData.Length) k.Scale = os + UnpackVec(sData, f * 6) * ss;
                    if (rData != null && f * 8 + 8 <= rData.Length) k.Rotation = UnpackQuat(rData, f * 8);
                }
                if (k.Rotation.LengthSquared() > 1e-8f) k.Rotation = Quaternion.Normalize(k.Rotation);
                if (vis != null && f / 8 < vis.Length) k.Visible = ((vis[f / 8] >> (f % 8)) & 1) != 0;
                keys[f] = k;
            }
            result[ti] = keys;
        }
        return result;
    }

    // ---------------------------------------------------------------- editing

    /// <summary>Scales all translations (offset and range, so the packed data stays untouched).</summary>
    public void ScaleTranslations(float factor)
    {
        foreach (var t in Tracks)
        {
            t.TransOffset *= factor;
            t.TransScale *= factor;
        }
    }

    /// <summary>
    /// Carries a change of the bone's bind transform into one track: every key K becomes K * <paramref name="delta"/>,
    /// where delta is the change in the parent's space (old bind⁻¹ · new bind). The motion stays the same; it just
    /// moves, turns and scales with the bone. Translation-only changes only touch the offset (packed data untouched);
    /// rotations rewrite the track's own rotation data and repack its translations.
    /// Returns false when delta cannot be applied (not a scale/rotation/translation). <paramref name="approximate"/>
    /// is set for non-uniform scale, which a track's scale/rotation/translation keys cannot express exactly.
    /// </summary>
    public bool Rebase(int trackIndex, Matrix4x4 delta, out bool approximate)
    {
        approximate = false;
        if (!Matrix4x4.Decompose(delta, out var s, out var qd, out var td)) return false;
        qd = Quaternion.Normalize(qd);
        bool rotates = new Vector3(qd.X, qd.Y, qd.Z).Length() > 1e-6f;
        approximate = MathF.Abs(s.X - s.Y) > 1e-4f * MathF.Abs(s.X) || MathF.Abs(s.X - s.Z) > 1e-4f * MathF.Abs(s.X);
        var t = Tracks[trackIndex];

        // scale keys
        t.ScaleOffset *= s;
        t.ScaleScale *= s;

        // translation keys: t' = rotate(t * s) + td
        Vector3 Move(Vector3 v) => (rotates ? Vector3.Transform(v * s, qd) : v * s) + td;
        if (!rotates)
        {
            t.TransOffset = t.TransOffset * s + td;
            t.TransScale *= s;
        }
        else
        {
            var slots = TranslationSlots(t);
            if (slots == null) t.TransOffset = Move(t.TransOffset);
            else
            {
                Vector3 ot = t.TransOffset, st = t.TransScale;
                var values = slots.Select(p => Move(ot + UnpackVec(p.data, p.offset) * st)).ToList();
                Vector3 min = values.Aggregate(Vector3.Min), max = values.Aggregate(Vector3.Max);
                var scale = (max - min) / 65535f;
                t.TransOffset = min;
                t.TransScale = scale;
                for (int i = 0; i < slots.Count; i++) PackVec(slots[i].data, slots[i].offset, values[i] - min, scale);
            }
        }

        // rotation keys: q' = q followed by qd
        if (rotates)
            foreach (var (data, offset) in RotationSlots(t))
                PackQuat(data, offset, Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Normalize(UnpackQuat(data, offset)), qd)));
        return true;
    }

    /// <summary>Where a track's per-frame translations are stored, or null when the translation is constant (offset only).</summary>
    List<(byte[] data, int offset)>? TranslationSlots(AnimTrack t)
    {
        var list = new List<(byte[], int)>();
        if (Version == 2)
        {
            int it = t.Index(14);
            var trans = DataChunks.FirstOrDefault(c => c.Type == 0x100A)?.Data;
            if (it == 0xFFFF || trans == null) return null;
            int block = Block(12, 3);
            for (int f = 0; f < Math.Max(1, StoredFrames); f++)
            {
                int o = (f * block + it / 3) * 6;
                if (o + 6 <= trans.Length) list.Add((trans, o));
            }
        }
        else
        {
            var data = t.Chunks.FirstOrDefault(c => c.Type == 0x1004)?.Data;
            if (data == null) return null;
            for (int o = 0; o + 6 <= data.Length; o += 6) list.Add((data, o));
        }
        return list.Count > 0 ? list : null;
    }

    /// <summary>Every stored rotation of a track: the default rotation and the per-frame data.</summary>
    List<(byte[] data, int offset)> RotationSlots(AnimTrack t)
    {
        var list = new List<(byte[], int)>();
        if (Version == 2)
        {
            if (t.Minis.FirstOrDefault(m => m.Type == 17) is { Data.Length: >= 8 } def) list.Add((def.Data, 0));
            int ir = t.Index(16);
            var rot = DataChunks.FirstOrDefault(c => c.Type == 0x1009)?.Data;
            if (ir != 0xFFFF && rot != null)
            {
                int block = Block(11, 4);
                for (int f = 0; f < Math.Max(1, StoredFrames); f++)
                {
                    int o = (f * block + ir / 4) * 8;
                    if (o + 8 <= rot.Length) list.Add((rot, o));
                }
            }
        }
        else
            foreach (var c in t.Chunks.Where(c => c.Type == 0x1006))
                for (int o = 0; o + 8 <= c.Data.Length; o += 8) list.Add((c.Data, o));
        return list;
    }

    static void PackVec(byte[] d, int o, Vector3 rel, Vector3 scale)
    {
        static ushort Q(float v, float s) => s > 0 ? (ushort)Math.Clamp(MathF.Round(v / s), 0, 65535) : (ushort)0;
        BitConverter.TryWriteBytes(d.AsSpan(o), Q(rel.X, scale.X));
        BitConverter.TryWriteBytes(d.AsSpan(o + 2), Q(rel.Y, scale.Y));
        BitConverter.TryWriteBytes(d.AsSpan(o + 4), Q(rel.Z, scale.Z));
    }

    internal static byte[] PackQuat(Quaternion q)
    {
        var d = new byte[8];
        PackQuat(d, 0, Quaternion.Normalize(q));
        return d;
    }

    static void PackQuat(byte[] d, int o, Quaternion q)
    {
        static short Q(float v) => (short)Math.Clamp(MathF.Round(v * 32767f), -32767, 32767);
        BitConverter.TryWriteBytes(d.AsSpan(o), Q(q.X));
        BitConverter.TryWriteBytes(d.AsSpan(o + 2), Q(q.Y));
        BitConverter.TryWriteBytes(d.AsSpan(o + 4), Q(q.Z));
        BitConverter.TryWriteBytes(d.AsSpan(o + 6), Q(q.W));
    }
}

/// <summary>
/// Plays an animation against a model: per-frame absolute bone transforms with interpolation.
/// Bones without a track keep their bind (model) transform.
/// </summary>
public sealed class AnimationPlayer
{
    readonly AloModel _model;
    readonly AloAnimation.Key[]?[] _keys; // per model bone
    public AloAnimation Animation { get; }
    public List<string> Warnings { get; } = new();

    public AnimationPlayer(AloModel model, AloAnimation anim)
    {
        _model = model;
        Animation = anim;
        _keys = new AloAnimation.Key[]?[model.Bones.Count];
        var decoded = anim.Decode();
        for (int i = 0; i < anim.Tracks.Count; i++)
        {
            var t = anim.Tracks[i];
            int b = t.BoneIndex;
            if (b < 0 || b >= model.Bones.Count || !string.Equals(model.Bones[b].Name, t.BoneName, StringComparison.OrdinalIgnoreCase))
                b = model.FindBone(t.BoneName);
            if (b < 0) { Warnings.Add($"Track for missing bone {t.BoneName}"); continue; }
            _keys[b] = decoded[i];
        }
    }

    public int AnimatedBones => _keys.Count(k => k != null);

    /// <summary>Absolute transforms and visibility at time <paramref name="seconds"/> (looping).</summary>
    public void Evaluate(float seconds, Matrix4x4[] abs, bool[] visible)
    {
        var a = Animation;
        int n = a.FrameCount;
        float ft = seconds * a.Fps;
        ft = ((ft % n) + n) % n;
        int f0 = (int)ft;
        float s = ft - f0;
        int f1 = f0 + 1;

        for (int b = 0; b < _model.Bones.Count; b++)
        {
            Matrix4x4 rel;
            bool vis = true;
            var k = _keys[b];
            if (k != null && k.Length > 0)
            {
                var k0 = k[Math.Min(f0, k.Length - 1)];
                var k1 = k[Math.Min(f1, k.Length - 1)];
                var q = Quaternion.Slerp(k0.Rotation, k1.Rotation, s);
                rel = Matrix4x4.CreateScale(Vector3.Lerp(k0.Scale, k1.Scale, s)) * Matrix4x4.CreateFromQuaternion(q) * Matrix4x4.CreateTranslation(Vector3.Lerp(k0.Translation, k1.Translation, s));
                vis = k0.Visible;
            }
            else rel = _model.Bones[b].Relative;
            int p = _model.Bones[b].Parent;
            abs[b] = p >= 0 && p < b ? rel * abs[p] : rel;
            visible[b] = vis;
        }
    }
}

/// <summary>
/// Finds the animations that belong to a model (MODEL_*.ALA next to it). When the folder also holds a model with a longer
/// matching name, the file is that one's: TROOPER_COMMANDER_IDLE_00 belongs to TROOPER_COMMANDER, not to TROOPER.
/// </summary>
public static class AnimationFiles
{
    /// <summary>Whether a model name longer than <paramref name="model"/> also fits the animation. Names come without extension.</summary>
    internal static bool BelongsToLonger(string anim, string model, Func<string, bool> isModel)
    {
        for (int cut = anim.LastIndexOf('_'); cut > model.Length; cut = anim.LastIndexOf('_', cut - 1))
            if (isModel(anim[..cut])) return true;
        return false;
    }

    /// <summary>Particle systems share the .ALO extension but own no animations.</summary>
    static bool IsModelFile(string path)
    {
        if (!File.Exists(path)) return false;
        using var fs = File.OpenRead(path);
        var head = new byte[4];
        return fs.ReadAtLeast(head, 4, throwOnEndOfStream: false) == 4 && Bin.U32(head, 0) == 0x200;
    }

    public static List<string> FindFor(string modelPath)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(modelPath))!;
        var prefix = Path.GetFileNameWithoutExtension(modelPath) + "_";
        if (!Directory.Exists(dir)) return new();
        var known = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        bool IsModel(string name) => known.TryGetValue(name, out var is_) ? is_ : known[name] = IsModelFile(Path.Combine(dir, name + ".alo"));
        var self = Path.GetFileNameWithoutExtension(modelPath);
        return Directory.EnumerateFiles(dir, prefix + "*.ala", new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive })
            .Where(f => Path.GetFileName(f).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                        && !BelongsToLonger(Path.GetFileNameWithoutExtension(f), self, IsModel))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The part of the animation file name after the model name, e.g. "_IDLE_00".</summary>
    public static string Suffix(string animPath, string modelPath)
    {
        var a = Path.GetFileNameWithoutExtension(animPath);
        var m = Path.GetFileNameWithoutExtension(modelPath);
        return a.StartsWith(m, StringComparison.OrdinalIgnoreCase) ? a[m.Length..] : "_" + a;
    }
}
