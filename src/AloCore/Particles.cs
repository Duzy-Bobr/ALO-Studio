using System.Numerics;

namespace AloCore;

/// <summary>
/// An Alamo particle effect (.ALO with root chunk 0x900), read for preview only.
/// Field meanings follow the GlyphX particle editor (MIT). Unknown fields are ignored.
/// </summary>
public sealed class ParticleEffect
{
    public enum Shape { Exact, Box, Cube, Sphere, Cylinder }

    /// <summary>A random vector: initial speed or spawn position.</summary>
    public sealed class RandomVector
    {
        public Shape Shape;
        public Vector3 Min, Max, Value;
        public float Side, SphereRadius, CylinderRadius, CylinderHeight;
        public bool SphereSurface, CylinderSurface;

        public Vector3 Sample(Random r)
        {
            float U(float a, float b) => a + (float)r.NextDouble() * (b - a);
            switch (Shape)
            {
                case Shape.Box: return new(U(Min.X, Max.X), U(Min.Y, Max.Y), U(Min.Z, Max.Z));
                case Shape.Cube: return new Vector3(U(-Side, Side), U(-Side, Side), U(-Side, Side)) / 2;
                case Shape.Sphere:
                {
                    float a = U(-MathF.PI, MathF.PI), z = U(-MathF.PI / 2, MathF.PI / 2), d = (SphereSurface ? 1 : U(0, 1)) * SphereRadius;
                    return new(d * MathF.Cos(z) * MathF.Cos(a), d * MathF.Cos(z) * MathF.Sin(a), d * MathF.Sin(z));
                }
                case Shape.Cylinder:
                {
                    float a = U(-MathF.PI, MathF.PI), d = (CylinderSurface ? 1 : U(0, 1)) * CylinderRadius;
                    return new(d * MathF.Cos(a), d * MathF.Sin(a), U(0, CylinderHeight));
                }
                default: return Value;
            }
        }
    }

    /// <summary>A value over a particle's life (time 0..1).</summary>
    public sealed class Track
    {
        public readonly List<(float time, float value)> Keys = new();
        public int Interpolation; // 0 linear, 1 smooth, 2 step

        public float At(float t)
        {
            if (Keys.Count == 0) return 0;
            for (int i = 1; i < Keys.Count; i++)
            {
                if (t > Keys[i].time) continue;
                var (t0, v0) = Keys[i - 1]; var (t1, v1) = Keys[i];
                float u = t1 > t0 ? Math.Clamp((t - t0) / (t1 - t0), 0, 1) : 1;
                if (Interpolation == 2) return u >= 1 ? v1 : v0;
                if (Interpolation == 1) u = u * u * (3 - 2 * u);
                return v0 + (v1 - v0) * u;
            }
            return Keys[^1].value;
        }

        /// <summary>Area under the curve from 0 to <paramref name="t"/>.</summary>
        public float Integral(float t)
        {
            const int steps = 8;
            float sum = 0;
            for (int i = 0; i < steps; i++) sum += At(t * (i + 0.5f) / steps);
            return sum * t / steps;
        }
    }

    public sealed class Emitter
    {
        public string Name = "", Texture = "";
        public int BlendMode, TextureFrames = 1, PerBurst = 1, Bursts, PerSecond;
        public bool UseBursts, WorldOriented, ObjectSpaceAcceleration, RandomDirection, RandomRotation, Grayscale, Weather, Heat, LinkToSystem, HasTail;
        public float InwardSpeed, InwardAcceleration, Gravity, Lifetime = 1, RandomScale, RandomLifetime, RotationAverage, RotationVariance, InitialDelay, BurstDelay, ParentLink, FreezeTime, SkipTime, TailSize;
        public Vector3 Acceleration;
        public Vector4 RandomColors;
        public RandomVector Speed = new(), Position = new();
        /// <summary>Red, green, blue, alpha, size, texture frame, rotation speed (turns per second).</summary>
        public Track[] Tracks = Enumerable.Range(0, 7).Select(_ => new Track()).ToArray();
        public int SpawnOnDeath = -1, SpawnDuringLife = -1;
        public bool IsChild;
        /// <summary>Left out of the preview by the user; not part of the file.</summary>
        public bool Muted;

        /// <summary>False for screen distortion, weather and stencil effects, which a simple viewport cannot show.</summary>
        public bool CanPreview => !Heat && !Weather && BlendMode is not (8 or 9 or 10);
    }

    public string Name = "";
    public readonly List<Emitter> Emitters = new();

    /// <summary>True for explosions and other effects that end by themselves.</summary>
    public bool BurnsOut => Emitters.Where(e => !e.IsChild).All(e => e.UseBursts && e.Bursts > 0);

    public static bool IsParticleFile(byte[] data) => data.Length >= 8 && Bin.U32(data, 0) == 0x900;

    public static ParticleEffect Load(byte[] data) => Read(ChunkNode.ParseAll(data));

    internal static ParticleEffect Read(List<ChunkNode> roots)
    {
        var root = roots.FirstOrDefault(c => c.Type == 0x900) ?? throw new InvalidDataException("Not a particle effect.");
        var fx = new ParticleEffect { Name = root.Find(0) is { } n ? Bin.Str(n.Data) : "" };
        foreach (var c in root.Find(0x800)?.Children ?? new()) if (c.Type == 0x700) fx.Emitters.Add(ReadEmitter(c));
        foreach (var e in fx.Emitters)
        {
            // links to a missing emitter, or to itself, would spawn forever
            if (e.SpawnOnDeath >= fx.Emitters.Count || (e.SpawnOnDeath >= 0 && fx.Emitters[e.SpawnOnDeath] == e)) e.SpawnOnDeath = -1;
            if (e.SpawnDuringLife >= fx.Emitters.Count || (e.SpawnDuringLife >= 0 && fx.Emitters[e.SpawnDuringLife] == e)) e.SpawnDuringLife = -1;
        }
        foreach (var e in fx.Emitters)
        {
            if (e.SpawnOnDeath >= 0) fx.Emitters[e.SpawnOnDeath].IsChild = true;
            if (e.SpawnDuringLife >= 0) fx.Emitters[e.SpawnDuringLife].IsChild = true;
        }
        return fx;
    }

    static Emitter ReadEmitter(ChunkNode node)
    {
        var e = new Emitter();
        bool linkUsed = node.Find(2) is { } props && MiniChunk.Parse(props.Data).Any(m => m.Type == 0x43 && m.Data.Any(b => b != 0));
        foreach (var c in node.Children)
            switch (c.Type)
            {
                case 0x02: foreach (var m in MiniChunk.Parse(c.Data)) ReadProperty(e, m); break;
                case 0x03: e.Texture = Bin.Str(c.Data); break;
                case 0x16: e.Name = Bin.Str(c.Data); break;
                case 0x29:
                {
                    var groups = c.Children.Select(g => g.Find(0x1101)?.Data).Where(d => d is { Length: >= 64 }).ToList();
                    if (groups.Count > 0) e.Speed = ReadGroup(groups[0]!);
                    if (groups.Count > 2) e.Position = ReadGroup(groups[2]!);
                    break;
                }
                case 0x01:
                {
                    int track = -1;
                    foreach (var t in c.Children)
                    {
                        if (t.Type == 0) track++;
                        if (track is >= 0 and < 7) ReadTrack(e.Tracks[track], t, color: track < 4);
                    }
                    foreach (var t in e.Tracks) t.Keys.Sort((a, b) => a.time.CompareTo(b.time));
                    break;
                }
                case 0x36:
                    foreach (var m in MiniChunk.Parse(c.Data).Where(m => m.Data.Length >= 4))
                        if (m.Type == 0x37) e.SpawnOnDeath = Bin.I32(m.Data, 0);
                        else if (m.Type == 0x39) e.SpawnDuringLife = Bin.I32(m.Data, 0);
                    break;
            }
        // with a fixed random angle, the rotation track holds the average angle instead of a speed
        if (e.RandomRotation) e.RotationAverage = e.Tracks[6].At(0);
        if (!linkUsed) e.ParentLink = 0;
        return e;
    }

    static void ReadTrack(Track track, ChunkNode node, bool color)
    {
        foreach (var m in MiniChunk.Parse(node.Data))
        {
            var d = m.Data;
            if (node.Type == 0 && m.Type is 2 or 3 && d.Length >= (color ? 1 : 4))
                track.Keys.Add((m.Type == 2 ? 0 : 1, color ? d[0] / 255f : Bin.F32(d, 0)));
            else if (node.Type == 0 && m.Type == 4) track.Interpolation = Bin.I32(d, 0);
            else if (node.Type == 1 && m.Type == 5 && d.Length >= 8)
                track.Keys.Add((Bin.F32(d, 4), color ? Bin.U32(d, 0) / 255f : Bin.F32(d, 0)));
        }
    }

    static RandomVector ReadGroup(byte[] d) => new()
    {
        Shape = (Shape)Bin.I32(d, 0), Min = Bin.V3(d, 4), Max = Bin.V3(d, 16), Side = Bin.F32(d, 28),
        SphereRadius = Bin.F32(d, 32), SphereSurface = Bin.U32(d, 36) != 0,
        CylinderRadius = Bin.F32(d, 40), CylinderSurface = Bin.U32(d, 44) != 0, CylinderHeight = Bin.F32(d, 48), Value = Bin.V3(d, 52),
    };

    static void ReadProperty(Emitter e, MiniChunk m)
    {
        var d = m.Data;
        bool B() => d.Length > 0 && d[0] != 0;
        int I() => d.Length >= 4 ? Bin.I32(d, 0) : 0;
        float F() => d.Length >= 4 ? Bin.F32(d, 0) : 0;
        switch (m.Type)
        {
            case 0x04: e.BlendMode = I(); break;
            case 0x07: e.UseBursts = B(); break;
            case 0x08: e.LinkToSystem = B(); break;
            case 0x09: e.InwardSpeed = -F(); break;
            case 0x0A when d.Length >= 12: e.Acceleration = Bin.V3(d, 0); break;
            case 0x0B: e.InwardAcceleration = -F(); break;
            case 0x0C: e.Gravity = F(); break;
            case 0x0F: e.Lifetime = F(); break;
            case 0x10: e.TextureFrames = Math.Max(1, I()); break;
            case 0x12: e.RandomScale = F(); break;
            case 0x13: e.RandomLifetime = F(); break;
            case 0x17: e.RotationVariance = Math.Clamp(F(), 0, 1); break;
            case 0x23: e.RandomDirection = B(); break;
            case 0x24: e.InitialDelay = F(); break;
            case 0x25: e.BurstDelay = F(); break;
            case 0x26: e.PerBurst = I(); break;
            case 0x27: e.Bursts = Math.Max(0, I()); break; // -1 and 0: endless
            case 0x28: e.ParentLink = F(); break;
            case 0x2A: e.PerSecond = I(); break;
            case 0x2C when d.Length >= 16: e.RandomColors = Bin.V4(d, 0); break;
            case 0x2D: e.Grayscale = B(); break;
            case 0x2E: e.WorldOriented = B(); break;
            case 0x32: e.FreezeTime = F(); break;
            case 0x33: e.SkipTime = F(); break;
            case 0x35: e.ObjectSpaceAcceleration = B(); break;
            case 0x3B: e.Heat = B(); break;
            case 0x3D: e.Weather = B(); break;
            case 0x41: e.HasTail = B(); break;
            case 0x42: e.TailSize = F(); break;
            case 0x48: e.RandomRotation = B(); break;
        }
    }
}

/// <summary>
/// Plays a <see cref="ParticleEffect"/>. Everything is relative to the object carrying the effect: when that flies
/// (<see cref="Flight"/>), particles that are not linked to it fall behind. Effects that burn out start again after a pause.
/// </summary>
public sealed class ParticleSimulation
{
    const int MaxParticles = 600;

    sealed class Source
    {
        public required ParticleEffect.Emitter Emitter;
        public Particle? Follow;              // the particle this emitter travels with
        public Vector3 Origin, WorldOrigin, LastOrigin, LastWorldOrigin;
        public Vector3 Velocity;              // through the world
        public double Next, FreezeAt = double.MaxValue;
        public int BurstsDone;
        public bool Once, Done, Frozen;
    }

    public sealed class Particle
    {
        internal Vector3 Start, Speed, LocalAccel, WorldAccel;
        internal Vector3 CarriedLocal, CarriedWorld; // moved along with, or left behind by, what it came from
        internal double Born;
        internal float Life, BaseScale, BaseRotation, Direction;
        internal object? Origin, Child;
        public required ParticleEffect.Emitter Emitter { get; init; }
        /// <summary>0..1 through its life.</summary>
        public float Age { get; internal set; }
        /// <summary>Position in the space of the bone the effect sits on.</summary>
        public Vector3 Position { get; internal set; }
        /// <summary>Movement that ignores the bone's rotation (gravity, world acceleration, flight).</summary>
        public Vector3 WorldOffset { get; internal set; }
        /// <summary>Speed for drawing tails, split the same way.</summary>
        public Vector3 Velocity { get; internal set; }
        public Vector3 WorldVelocity { get; internal set; }
        public float Size { get; internal set; }
        /// <summary>Radians.</summary>
        public float Rotation { get; internal set; }
    }

    readonly ParticleEffect _fx;
    readonly Random _random;
    readonly List<Source> _sources = new();
    readonly List<Particle> _particles = new();
    double _time, _idle;

    public IReadOnlyList<Particle> Particles => _particles;

    /// <summary>World velocity of the object carrying the effect, in units per second.</summary>
    public Vector3 Flight { get; set; }

    /// <summary>False: play once and stay empty.</summary>
    public bool Repeat { get; set; } = true;

    public ParticleSimulation(ParticleEffect fx, int seed, Vector3 flight = default)
    {
        _fx = fx;
        _random = new Random(seed);
        Flight = flight;
        Restart();
    }

    public void Restart()
    {
        _idle = 0;
        _sources.Clear();
        _particles.Clear();
        foreach (var e in _fx.Emitters.Where(e => !e.IsChild)) AddSource(e, null, Vector3.Zero, Vector3.Zero, once: false);
    }

    Source? AddSource(ParticleEffect.Emitter e, Particle? follow, Vector3 origin, Vector3 worldOrigin, bool once)
    {
        if (_sources.Count >= MaxParticles) return null;
        double start = _time - e.SkipTime;
        var s = new Source
        {
            Emitter = e, Follow = follow, Origin = origin, WorldOrigin = worldOrigin, LastOrigin = origin, LastWorldOrigin = worldOrigin, Once = once, Next = start + e.InitialDelay,
            Velocity = follow == null && !once ? Flight : Vector3.Zero,
        };
        if (e.FreezeTime > 0 && e.FreezeTime >= e.SkipTime) s.FreezeAt = start + e.FreezeTime;
        _sources.Add(s);
        return s;
    }

    float Between(float a, float b) => a + (float)_random.NextDouble() * (b - a);

    public void Advance(double seconds)
    {
        if (seconds <= 0) return;
        // small steps keep emitters that follow a particle on its path
        int steps = Math.Clamp((int)Math.Ceiling(seconds / 0.04), 1, 200);
        for (int i = 0; i < steps; i++) Step(seconds / steps);
    }

    void Step(double dt)
    {
        _time += dt;
        foreach (var s in _sources) if (_time >= s.FreezeAt) s.Frozen = true;

        // particles first move themselves, oldest (possible parents) first; children are carried by what their parent did
        var travelled = new Dictionary<object, (Vector3 local, Vector3 world)>();
        foreach (var s in _sources) if (s.Follow == null) travelled[s] = (Vector3.Zero, s.Once ? Vector3.Zero : Flight * (float)dt);
        var dead = new List<Particle>();
        foreach (var p in _particles)
        {
            if (p.Origin is Source { Frozen: true }) p.Born += dt;
            var before = (p.Position, p.WorldOffset);
            var back = Flight * (float)dt;
            if (!p.Emitter.LinkToSystem) p.CarriedWorld -= back;
            if (p.Emitter.ParentLink != 0 && p.Origin is { } o && travelled.TryGetValue(o, out var by))
            {
                p.CarriedLocal += by.local * p.Emitter.ParentLink;
                p.CarriedWorld += by.world * p.Emitter.ParentLink;
            }
            if (_time - p.Born >= p.Life) { dead.Add(p); continue; }
            Move(p);
            // the emitter riding on this particle: how far it came through the world
            if (p.Child is Source child) travelled[child] = (p.Position - before.Position, p.WorldOffset - before.WorldOffset + back);
        }
        if (dead.Count > 0) _particles.RemoveAll(dead.Contains);
        foreach (var p in dead)
        {
            if (p.Child is Source c) c.Done = true;
            if (p.Emitter.SpawnOnDeath >= 0) AddSource(_fx.Emitters[p.Emitter.SpawnOnDeath], null, p.Position, p.WorldOffset, once: true);
        }
        for (int i = 0; i < _sources.Count; i++) if (!_sources[i].Done) Emit(_sources[i], dt);
        _sources.RemoveAll(s => s.Done);

        _idle = _particles.Count == 0 && _sources.Count == 0 ? _idle + dt : 0;
        if (_idle > 1 && Repeat) Restart();
    }

    void Emit(Source s, double dt)
    {
        var e = s.Emitter;
        s.LastOrigin = s.Origin; s.LastWorldOrigin = s.WorldOrigin;
        if (s.Follow != null)
        {
            s.Origin = s.Follow.Position; s.WorldOrigin = s.Follow.WorldOffset;
            s.Velocity = (s.Origin - s.LastOrigin + s.WorldOrigin - s.LastWorldOrigin) / (float)dt + Flight;
        }
        if (s.Frozen) return;
        for (int guard = 0; s.Next <= _time && !s.Done && guard < 3000; guard++)
        {
            int count = e.UseBursts ? e.PerBurst : 1;
            if (!e.UseBursts && e.PerSecond <= 0) { s.Done = true; return; }
            for (int i = 0; i < count && _particles.Count < MaxParticles; i++) Spawn(s, s.Next, dt);
            s.Next += e.UseBursts ? Math.Max(0.01, e.BurstDelay) : 1.0 / e.PerSecond;
            s.BurstsDone++;
            if (s.Once || (e.UseBursts && e.Bursts > 0 && s.BurstsDone >= e.Bursts)) s.Done = true;
        }
        if (s.Next < _time) s.Next = _time; // fell behind: do not try to catch up
    }

    void Spawn(Source s, double at, double dt)
    {
        var e = s.Emitter;
        float life = Math.Max(0.01f, e.Lifetime * Between(1 - e.RandomLifetime, 1));
        float age = (float)(_time - at);
        if (age >= life) return; // from the skipped time, already over
        // fast emitters spawn several times per step: spread them along the way
        float along = Math.Clamp((float)(1 - age / dt), 0, 1);
        var origin = Vector3.Lerp(s.LastOrigin, s.Origin, along);
        var world = Vector3.Lerp(s.LastWorldOrigin, s.WorldOrigin, along);
        var offset = e.Position.Sample(_random);
        var outward = offset.LengthSquared() > 1e-12f ? Vector3.Normalize(offset) : Vector3.Zero;
        var accel = e.ObjectSpaceAcceleration ? e.Acceleration : Vector3.Zero;
        var p = new Particle
        {
            Emitter = e, Origin = s, Born = at,
            Start = origin + offset,
            CarriedWorld = world - (e.LinkToSystem ? Vector3.Zero : Flight * age) + s.Velocity * (e.ParentLink * age),
            Speed = e.Speed.Sample(_random) - outward * e.InwardSpeed,
            LocalAccel = accel - outward * e.InwardAcceleration,
            // engine gravity is a unit vector, so the emitter's value is the acceleration itself
            WorldAccel = (e.ObjectSpaceAcceleration ? Vector3.Zero : e.Acceleration) - Vector3.UnitZ * e.Gravity,
            Life = life,
            BaseScale = Between(1 - e.RandomScale, 1),
            BaseRotation = e.RandomRotation ? e.RotationAverage * (1 + Between(-e.RotationVariance, e.RotationVariance)) : 0,
            Direction = e.RandomDirection && _random.Next(2) == 0 ? -1 : 1,
        };
        Move(p);
        _particles.Add(p);
        if (e.SpawnDuringLife >= 0) p.Child = AddSource(_fx.Emitters[e.SpawnDuringLife], p, p.Position, p.WorldOffset, once: false);
    }

    void Move(Particle p)
    {
        float t = (float)(_time - p.Born);
        p.Age = Math.Clamp(t / p.Life, 0, 1);
        p.Position = p.Start + p.CarriedLocal + (p.Speed + p.LocalAccel * (0.5f * t)) * t;
        p.WorldOffset = p.CarriedWorld + p.WorldAccel * (0.5f * t * t);
        p.Velocity = p.Speed + p.LocalAccel * t;
        p.WorldVelocity = p.WorldAccel * t + (p.Origin is Source s ? s.Velocity * p.Emitter.ParentLink : Vector3.Zero);
        p.Size = p.BaseScale * p.Emitter.Tracks[4].At(p.Age);
        float turns = p.BaseRotation + (p.Emitter.RandomRotation ? 0 : p.Emitter.Tracks[6].Integral(p.Age) * p.Life);
        p.Rotation = turns * MathF.Tau * p.Direction;
    }
}

/// <summary>Finds the file a proxy spawns.</summary>
public static class ProxyFile
{
    static readonly System.Text.RegularExpressions.Regex Suffix = new(@"_(ALT|LOD)(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <param name="Path">Null when the file is inside a MEG.</param>
    public sealed record Found(byte[] Data, string FileName, string Source, string? Path);

    /// <summary>The damage level in a name such as P_SMOKE_ALT2, or -1 when it has none.</summary>
    public static int AltLevel(string proxyName) =>
        Suffix.Matches(proxyName).FirstOrDefault(m => m.Groups[1].Value.Equals("ALT", StringComparison.OrdinalIgnoreCase)) is { } m && int.TryParse(m.Groups[2].Value, out int n) ? n : -1;

    /// <summary>Looks for the name as written, then without its _ALT and _LOD endings.</summary>
    public static Found? Find(TextureResolver files, string proxyName)
    {
        foreach (var n in Candidates(proxyName))
            if (files.LoadModelFile(n + ".alo") is { } f) return new Found(f.data, n + ".alo", f.source, f.path);
        return null;
    }

    static IEnumerable<string> Candidates(string proxyName)
    {
        var name = proxyName.Trim();
        if (name.EndsWith(".alo", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        return name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ? Array.Empty<string>() : new[] { name, Suffix.Replace(name, "") }.Distinct().Where(n => n.Length > 0);
    }

    /// <summary>True when the proxy would spawn this file (by name, without looking for better matches).</summary>
    public static bool Names(string proxyName, string fileName) =>
        Candidates(proxyName).Contains(Path.GetFileNameWithoutExtension(fileName), StringComparer.OrdinalIgnoreCase);

    public static string Describe(TextureResolver files, string proxyName)
    {
        try
        {
            if (Find(files, proxyName) is not { } f) return "not found in the mod or the game";
            if (!ParticleEffect.IsParticleFile(f.Data)) return $"{f.FileName} ({f.Source}) is not a particle effect, so it is not shown";
            var fx = ParticleEffect.Load(f.Data);
            int skipped = fx.Emitters.Count(e => !e.CanPreview);
            var missing = fx.Emitters.Where(e => e.CanPreview && files.SourceOf(e.Texture) == null).Select(e => e.Texture).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return $"{f.FileName} ({f.Source})" + (skipped > 0 ? $"; {skipped} of {fx.Emitters.Count} emitters cannot be previewed (heat, weather or shadow)" : "")
                + (missing.Count > 0 ? "; missing texture " + string.Join(", ", missing) : "");
        }
        catch (Exception e) { return "cannot be read: " + e.Message; }
    }
}
