using System.Numerics;
using System.Security;
using System.Text;

namespace AloCore;

/// <summary>
/// Generates EaW/FoC hardpoint XML (the &lt;HardPoints&gt; files listed in HardpointDataFiles.xml) from a model's bones.
/// Default values per type are the most common values in real hardpoint files.
/// </summary>
public static class HardpointXml
{
    public static readonly string[] Types =
    {
        "HARD_POINT_WEAPON_LASER", "HARD_POINT_WEAPON_ION_CANNON", "HARD_POINT_WEAPON_MISSILE", "HARD_POINT_WEAPON_TORPEDO",
        "HARD_POINT_SHIELD_GENERATOR", "HARD_POINT_ENGINE", "HARD_POINT_FIGHTER_BAY", "HARD_POINT_ENABLE_SPECIAL_ABILITY", "HARD_POINT_DUMMY_ART",
    };

    public static bool IsWeapon(string type) => type.Contains("_WEAPON_");

    public sealed class TypeDefaults
    {
        public string Tooltip = "", DeathParticles = "New_Space_Explosion_Small_Heat", DeathSfx = "", Projectile = "", FireSfx = "";
        public float Health = 900, ConeWidth = 180, ConeHeight = 180, Range = 2200, MinRecharge = 4.5f, MaxRecharge = 6, PulseDelay = 0.45f;
        public int PulseCount = 2;
        public float RepairCost = 1.3f, RepairAmount = 0.5f;
    }

    public static TypeDefaults DefaultsFor(string type, bool turbolaser = false) => type switch
    {
        "HARD_POINT_WEAPON_LASER" when turbolaser => new() { Tooltip = "TEXT_WEAPON_TURBOLASER", DeathSfx = "Unit_Hardpoint_Turbo_Laser_Death", Projectile = "Proj_Ship_Turbolaser_Green", FireSfx = "Unit_Turbo_Fire" },
        "HARD_POINT_WEAPON_LASER" => new() { Tooltip = "TEXT_WEAPON_LASERCANNON", DeathSfx = "Unit_Hardpoint_Laser_Death", Projectile = "Proj_Ship_Laser_Medium_G", FireSfx = "Unit_Empire_Ship_Laser_Cannon_Fire", Range = 1200, MinRecharge = 1.3f, MaxRecharge = 1.8f, PulseCount = 5, PulseDelay = 0.18f },
        "HARD_POINT_WEAPON_ION_CANNON" => new() { Tooltip = "TEXT_WEAPON_IONCANNON", DeathSfx = "Unit_Hardpoint_Ion_Death", Projectile = "Proj_Ship_Ion_Cannon", FireSfx = "Unit_Ion_Fire", Range = 1400, MinRecharge = 8, MaxRecharge = 11, PulseCount = 1, PulseDelay = 0 },
        "HARD_POINT_WEAPON_MISSILE" => new() { Tooltip = "TEXT_WEAPON_CONCUSSIONMISSILE", DeathSfx = "Unit_Hardpoint_Missile_Death", Projectile = "Proj_Concussion_Missile", FireSfx = "Unit_Missile_Fire", MinRecharge = 10, MaxRecharge = 14, PulseDelay = 0.8f },
        "HARD_POINT_WEAPON_TORPEDO" => new() { Tooltip = "TEXT_WEAPON_TORPEDOES", DeathSfx = "Unit_Hardpoint_Torpedo_Death", Projectile = "Proj_Proton_Torpedo", FireSfx = "Unit_Torpedo_Fire", Range = 1460, MinRecharge = 12, MaxRecharge = 18, PulseDelay = 0.8f },
        "HARD_POINT_SHIELD_GENERATOR" => new() { Tooltip = "TEXT_SHIELD_GENERATOR_HARDPOINT", DeathSfx = "Unit_Hardpoint_Shields_Death", Health = 1300, RepairCost = 1.5f },
        "HARD_POINT_ENGINE" => new() { Tooltip = "TEXT_ENGINE_HARDPOINT", DeathSfx = "Unit_Hardpoint_Engines_Death", Health = 300 },
        "HARD_POINT_FIGHTER_BAY" => new() { Tooltip = "TEXT_FIGHTER_BAY_HARDPOINT", DeathSfx = "Unit_Hardpoint_Bay_Death", Health = 2000, RepairCost = 1.5f },
        "HARD_POINT_ENABLE_SPECIAL_ABILITY" => new() { Tooltip = "TEXT_COMM_ARRAY_HARDPOINT", DeathSfx = "Unit_Hardpoint_Shields_Death", DeathParticles = "Large_Explosion_Space", RepairCost = 1.5f },
        _ => new() { Health = 100 },
    };

    /// <summary>Guesses the hardpoint type from the usual EaW bone naming (HP_TBL01, HP_IC02, HP_MIS01, HP_SPAWN01, HP_S01, HP_E01 ...).</summary>
    public static string GuessType(string boneName, out bool turbolaser)
    {
        var n = boneName.ToUpperInvariant();
        if (n.StartsWith("HP_")) n = n[3..];
        turbolaser = false;
        bool Has(params string[] keys) => keys.Any(k => n.StartsWith(k) || n.Contains("_" + k));
        if (Has("TBL", "TURBO", "TL")) { turbolaser = true; return "HARD_POINT_WEAPON_LASER"; }
        if (Has("ION", "IC")) return "HARD_POINT_WEAPON_ION_CANNON";
        if (Has("MIS", "MISSILE", "CM", "CON")) return "HARD_POINT_WEAPON_MISSILE";
        if (Has("TORP", "TOR", "PT")) return "HARD_POINT_WEAPON_TORPEDO";
        if (Has("SPAWN", "HANGAR", "BAY", "FB")) return "HARD_POINT_FIGHTER_BAY";
        if (Has("SHIELD", "SG", "SHD")) return "HARD_POINT_SHIELD_GENERATOR";
        if (Has("ENG", "ENGINE")) return "HARD_POINT_ENGINE";
        if (Has("TRACTOR", "GRAV", "COMM", "SPECIAL", "TB", "GW")) return "HARD_POINT_ENABLE_SPECIAL_ABILITY";
        if (Has("LC", "LAS", "LASER", "PD", "AA")) return "HARD_POINT_WEAPON_LASER";
        if (Has("S")) return "HARD_POINT_SHIELD_GENERATOR";   // HP_S01
        if (Has("E")) return "HARD_POINT_ENGINE";             // HP_E01
        if (Has("T")) return "HARD_POINT_ENABLE_SPECIAL_ABILITY"; // HP_T01 (tractor)
        return "HARD_POINT_WEAPON_LASER";
    }

    public sealed class Spec
    {
        public string Name = "", Type = "", Bone = "";
        public bool Targetable = true, Destroyable = true;
        public string? FireBoneA, FireBoneB, DamageParticles, CollisionMesh, DamageDecal, ModelToAttach;
        /// <summary>Bones inside the attached model that turn and elevate. Written only when <see cref="TurretBone"/> is set.</summary>
        public string? TurretBone, BarrelBone;
        public TypeDefaults Values = new();
        /// <summary>How the damage bone was found (not exported).</summary>
        public string? DamageHow;
        public int DamageBoneIndex = -1;
    }

    // ------------------------------------------------------------------ damage proxies

    /// <summary>A damage bone for one hardpoint and how it was matched.</summary>
    public sealed record DamageLink(string Bone, string How, int BoneIndex);

    /// <summary>Bones that look like hardpoints: HP_* without the *EMITDAMAGE helpers.</summary>
    public static IEnumerable<int> HardpointBones(AloModel m) =>
        Enumerable.Range(0, m.Bones.Count).Where(i => m.Bones[i].Name.StartsWith("HP_", StringComparison.OrdinalIgnoreCase)
                                                    && !m.Bones[i].Name.Contains("EMITDAMAGE", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A proxy that is shown when a hardpoint is damaged: named *DAMAGE* / *DMG*, and either hidden until then,
    /// named for hardpoints (P_HP_...), or sitting below an *EMITDAMAGE bone. Hull sparks (PI_DAMAGE_ELEC, visible) are not.
    /// </summary>
    public static bool IsHardpointDamageProxy(AloModel m, Proxy p)
    {
        var n = p.Name.ToUpperInvariant();
        if (!n.Contains("DAMAGE") && !n.Contains("DMG")) return false;
        if (p.Hidden || n.Contains("HP_") || n.Contains("_HP")) return true;
        for (int b = p.Bone; b >= 0; b = m.Bones[b].Parent)
            if (m.Bones[b].Name.Contains("EMITDAMAGE", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>
    /// New names for damage bones whose name is shared with other bones, so each hardpoint's Damage_Particles
    /// points at exactly one bone: the hardpoint's bone name + "_EMITDAMAGE" (with a number if that is taken).
    /// </summary>
    public static Dictionary<int, string> UniqueDamageNames(AloModel m, IEnumerable<(int hardpoint, int damageBone)> links)
    {
        var used = new HashSet<string>(m.Bones.Select(b => b.Name), StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<int, string>();
        foreach (var (hp, dmg) in links)
        {
            if (dmg < 0 || result.ContainsKey(dmg)) continue;
            var name = m.Bones[dmg].Name;
            if (m.Bones.Count(b => b.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) < 2) continue;
            var baseName = m.Bones[hp].Name + "_EMITDAMAGE"; // the usual EaW name, and not mistaken for a hardpoint
            var candidate = baseName;
            for (int n = 2; used.Contains(candidate); n++) candidate = $"{baseName}{n}";
            used.Add(candidate);
            result[dmg] = candidate;
        }
        return result;
    }

    /// <summary>Bones carrying hardpoint damage proxies, plus *EMITDAMAGE bones: the choices for Damage_Particles.</summary>
    public static List<string> DamageBoneCandidates(AloModel m)
    {
        var set = new List<string>();
        foreach (var p in m.Proxies.Where(p => IsHardpointDamageProxy(m, p)))
            if (!set.Contains(m.Bones[p.Bone].Name, StringComparer.OrdinalIgnoreCase)) set.Add(m.Bones[p.Bone].Name);
        foreach (var b in m.Bones.Where(b => b.Name.Contains("EMITDAMAGE", StringComparison.OrdinalIgnoreCase)))
            if (!set.Contains(b.Name, StringComparer.OrdinalIgnoreCase)) set.Add(b.Name);
        return set;
    }

    /// <summary>
    /// Assigns damage bones to hardpoints. In order:
    /// 1. a damage proxy below the hardpoint bone (the branch right below the hardpoint is used, e.g. HP_TBL03_EMITDAMAGE);
    /// 2. an *EMITDAMAGE bone named after the hardpoint;
    /// 3. damage proxies that belong to no hardpoint go to the nearest hardpoint, each proxy bone to one hardpoint.
    /// </summary>
    public static Dictionary<int, DamageLink> LinkDamageBones(AloModel m, IEnumerable<int> hardpoints)
    {
        var hps = hardpoints.Distinct().ToList();
        var hpSet = hps.ToHashSet();
        var result = new Dictionary<int, DamageLink>();
        var abs = m.ComputeAbsoluteTransforms();
        var loose = new List<int>(); // proxy bones outside every hardpoint

        foreach (var p in m.Proxies.Where(p => IsHardpointDamageProxy(m, p)))
        {
            // the closest hardpoint above the proxy, and the branch bone right below it
            int branch = p.Bone, owner = -1;
            for (int b = p.Bone; b >= 0; b = m.Bones[b].Parent)
            {
                if (hpSet.Contains(b)) { owner = b; break; }
                branch = b;
            }
            if (owner < 0) { if (!loose.Contains(p.Bone)) loose.Add(p.Bone); continue; }
            if (result.ContainsKey(owner)) continue;
            int target = branch == owner ? p.Bone : branch;
            result[owner] = new DamageLink(m.Bones[target].Name, $"proxy {p.Name} below the hardpoint", target);
        }

        foreach (var h in hps.Where(h => !result.ContainsKey(h)))
        {
            var stem = m.Bones[h].Name.ToUpperInvariant();
            var below = Descendants(m, h).ToHashSet();
            int emit = below.Where(i => m.Bones[i].Name.Contains("EMITDAMAGE", StringComparison.OrdinalIgnoreCase)).DefaultIfEmpty(-1).Min();
            string how = "EMITDAMAGE bone below the hardpoint";
            if (emit < 0)
            {
                emit = Enumerable.Range(0, m.Bones.Count).FirstOrDefault(i => i != h
                    && m.Bones[i].Name.ToUpperInvariant() is var n && n.StartsWith(stem) && n.Contains("EMITDAMAGE")
                    && n.Length > stem.Length && !char.IsDigit(n[stem.Length]), -1);
                how = "EMITDAMAGE bone named after the hardpoint";
            }
            if (emit >= 0) result[h] = new DamageLink(m.Bones[emit].Name, how, emit);
        }

        // loose proxy bones: each goes to its nearest hardpoint, but only when that hardpoint is clearly the closest
        // (less than 60% of the distance to the runner-up); a hardpoint keeps the closest one it gets
        var claims = new Dictionary<int, (int bone, float dist)>();
        foreach (var lb in loose)
        {
            if (hps.Count == 0) break;
            var pos = abs[lb].Translation;
            var byDist = hps.Select(h => (h, d: Vector3.Distance(abs[h].Translation, pos))).OrderBy(x => x.d).Take(2).ToList();
            var (best, d) = byDist[0];
            if (byDist.Count > 1 && d > 0.6f * byDist[1].d) continue; // ambiguous: leave it to the user
            if (!claims.TryGetValue(best, out var c) || d < c.dist) claims[best] = (lb, d);
        }
        foreach (var (h, c) in claims)
            if (!result.ContainsKey(h))
                result[h] = new DamageLink(m.Bones[c.bone].Name, $"nearest damage proxy, {c.dist:0.#} units away (check)", c.bone);
        return result;
    }

    /// <summary>Builds a spec for a bone, finding fire / damage bones and collision meshes by EaW naming habits.</summary>
    public static Spec Describe(AloModel m, int bone, string namePrefix, string? forceType = null)
    {
        var b = m.Bones[bone];
        var guessed = GuessType(b.Name, out bool turbo);
        var turret = Turrets.On(m, bone);
        if (turret?.Source.TurretBone != null && !IsWeapon(guessed)) guessed = "HARD_POINT_WEAPON_LASER";
        var type = forceType ?? guessed;
        if (type != guessed) turbo = false;
        var spec = new Spec { Bone = b.Name, Type = type, Values = DefaultsFor(type, turbo) };
        var suffix = b.Name.StartsWith("HP_", StringComparison.OrdinalIgnoreCase) ? b.Name[3..] : b.Name;
        spec.Name = namePrefix + suffix;

        var descendants = Descendants(m, bone).ToList();
        string Stem(string s) => s.ToUpperInvariant();
        var stem = Stem(b.Name);

        // fire points: FP*, MUZZLE*, *FIRE* below the hardpoint bone; otherwise the bone itself
        var fire = descendants.Where(d => { var n = Stem(m.Bones[d].Name); return n.StartsWith("FP") || n.Contains("MUZZLE") || n.Contains("FIRE"); }).Select(d => m.Bones[d].Name).ToList();
        spec.FireBoneA = fire.Count > 0 ? fire[0] : b.Name;
        spec.FireBoneB = fire.Count > 1 ? fire[1] : spec.FireBoneA;
        if (turret != null)
        {
            // with an attached model the game looks fire bones up in that model
            spec.ModelToAttach = turret.FileName;
            spec.TurretBone = turret.Source.TurretBone;
            spec.BarrelBone = turret.Source.BarrelBone;
            if (turret.Source.FireBones.Count > 0)
            {
                spec.FireBoneA = turret.Source.FireBones[0];
                spec.FireBoneB = turret.Source.FireBones.ElementAtOrDefault(1) ?? spec.FireBoneA;
            }
        }

        // damage particles: the bone whose (hidden) damage proxies the game shows when this hardpoint is hit
        if (LinkDamageBones(m, HardpointBones(m).Append(bone)).TryGetValue(bone, out var link))
        {
            spec.DamageParticles = link.Bone;
            spec.DamageHow = link.How;
            spec.DamageBoneIndex = link.BoneIndex;
        }

        // collision mesh and blast decal attached to (or named after) the hardpoint
        var near = new HashSet<int>(descendants) { bone };
        foreach (var o in m.Meshes)
        {
            var n = Stem(o.Name);
            bool related = near.Contains(o.Bone) || n.StartsWith(stem);
            if (!related) continue;
            if (spec.CollisionMesh == null && (n.Contains("COLL") || o.SubMeshes.Any(s => s.Shader.Contains("Collision", StringComparison.OrdinalIgnoreCase)))) spec.CollisionMesh = o.Name;
            else if (spec.DamageDecal == null && n.Contains("BLAST")) spec.DamageDecal = o.Name;
        }
        return spec;
    }

    static IEnumerable<int> Descendants(AloModel m, int bone)
    {
        foreach (int c in m.Children(bone))
        {
            yield return c;
            foreach (int d in Descendants(m, c)) yield return d;
        }
    }

    static string F(float v) => v.ToString("0.0##", System.Globalization.CultureInfo.InvariantCulture);
    static string X(string s) => SecurityElement.Escape(s) ?? "";

    static readonly (string target, int value)[] Inaccuracy =
    {
        ("Fighter", 5), ("Bomber", 4), ("Gunship", 14), ("Transport", 14), ("Corvette", 8),
        ("Frigate", 10), ("Capital", 8), ("SpaceStructure", 8), ("Super", 8),
    };

    public static string ToXml(IEnumerable<Spec> specs, string? comment = null)
    {
        var list = specs.ToList();
        var sb = new StringBuilder();
        sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        if (comment != null) sb.AppendLine($"<!-- {X(comment)} -->");
        sb.AppendLine($"<!-- Add to the unit: <HardPoints> {string.Join(", ", list.Select(s => s.Name))} </HardPoints> -->");
        sb.AppendLine("<HardPoints>");
        foreach (var s in list)
        {
            var v = s.Values;
            sb.AppendLine();
            sb.AppendLine($"\t<HardPoint Name=\"{X(s.Name)}\">");
            sb.AppendLine($"\t\t<Type> {s.Type} </Type>");
            sb.AppendLine($"\t\t<Is_Targetable>{(s.Targetable ? "Yes" : "No")}</Is_Targetable>");
            sb.AppendLine($"\t\t<Is_Destroyable>{(s.Destroyable ? "Yes" : "No")}</Is_Destroyable>");
            if (v.Tooltip.Length > 0) sb.AppendLine($"\t\t<Tooltip_Text>{X(v.Tooltip)}</Tooltip_Text>");
            sb.AppendLine($"\t\t<Health>{F(v.Health)}</Health>");
            if (s.Destroyable)
            {
                sb.AppendLine($"\t\t<Repair_Cost_Per_Frame>{F(v.RepairCost)}</Repair_Cost_Per_Frame>");
                sb.AppendLine($"\t\t<Repair_Amount_Per_Frame>{F(v.RepairAmount)}</Repair_Amount_Per_Frame>");
                sb.AppendLine();
                sb.AppendLine($"\t\t<Death_Explosion_Particles> {X(v.DeathParticles)} </Death_Explosion_Particles>");
                if (v.DeathSfx.Length > 0) sb.AppendLine($"\t\t<Death_Explosion_SFXEvent>{X(v.DeathSfx)}</Death_Explosion_SFXEvent>");
            }
            sb.AppendLine();
            if (!string.IsNullOrEmpty(s.ModelToAttach)) sb.AppendLine($"\t\t<Model_To_Attach>{X(s.ModelToAttach)}</Model_To_Attach>");
            sb.AppendLine($"\t\t<Attachment_Bone>{X(s.Bone)}</Attachment_Bone>");
            if (s.CollisionMesh != null) sb.AppendLine($"\t\t<Collision_Mesh>{X(s.CollisionMesh)}</Collision_Mesh>");
            if (s.DamageDecal != null) sb.AppendLine($"\t\t<Damage_Decal>{X(s.DamageDecal)}</Damage_Decal>");
            if (s.DamageParticles != null) sb.AppendLine($"\t\t<Damage_Particles>{X(s.DamageParticles)}</Damage_Particles>");

            if (IsWeapon(s.Type))
            {
                sb.AppendLine();
                if (s.TurretBone != null)
                {
                    sb.AppendLine("\t\t<Is_Turret> Yes </Is_Turret>");
                    sb.AppendLine("\t\t<Turret_Rest_Angle> 0.0, 0.0, 0.0 </Turret_Rest_Angle>");
                    sb.AppendLine("\t\t<Turret_Rotation_Offset> 0.0, 0.0, 0.0 </Turret_Rotation_Offset>");
                    sb.AppendLine("\t\t<Turret_Rotate_Speed> 0.5 </Turret_Rotate_Speed>");
                    sb.AppendLine("\t\t<Turret_Rotate_Extent_Degrees> 90.0 </Turret_Rotate_Extent_Degrees>");
                    sb.AppendLine("\t\t<Turret_Elevate_Extent_Degrees> 90.0 </Turret_Elevate_Extent_Degrees>");
                    sb.AppendLine($"\t\t<Turret_Bone_Name>{X(s.TurretBone)}</Turret_Bone_Name>");
                    if (s.BarrelBone != null) sb.AppendLine($"\t\t<Barrel_Bone_Name>{X(s.BarrelBone)}</Barrel_Bone_Name>");
                }
                sb.AppendLine($"\t\t<Fire_Bone_A>{X(s.FireBoneA ?? s.Bone)}</Fire_Bone_A>");
                sb.AppendLine($"\t\t<Fire_Bone_B>{X(s.FireBoneB ?? s.FireBoneA ?? s.Bone)}</Fire_Bone_B>");
                sb.AppendLine($"\t\t<Fire_Cone_Width>{F(v.ConeWidth)}</Fire_Cone_Width>");
                sb.AppendLine($"\t\t<Fire_Cone_Height>{F(v.ConeHeight)}</Fire_Cone_Height>");
                sb.AppendLine($"\t\t<Fire_Projectile_Type>{X(v.Projectile)}</Fire_Projectile_Type>");
                sb.AppendLine($"\t\t<Fire_Min_Recharge_Seconds>{F(v.MinRecharge)}</Fire_Min_Recharge_Seconds>");
                sb.AppendLine($"\t\t<Fire_Max_Recharge_Seconds>{F(v.MaxRecharge)}</Fire_Max_Recharge_Seconds>");
                sb.AppendLine($"\t\t<Fire_Pulse_Count>{v.PulseCount}</Fire_Pulse_Count>");
                sb.AppendLine($"\t\t<Fire_Pulse_Delay_Seconds>{F(v.PulseDelay)}</Fire_Pulse_Delay_Seconds>");
                sb.AppendLine($"\t\t<Fire_Range_Distance>{F(v.Range)}</Fire_Range_Distance>");
                if (v.FireSfx.Length > 0) sb.AppendLine($"\t\t<Fire_SFXEvent>{X(v.FireSfx)}</Fire_SFXEvent>");
                sb.AppendLine();
                foreach (var (t, val) in Inaccuracy) sb.AppendLine($"\t\t<Fire_Inaccuracy_Distance> {t}, {val} </Fire_Inaccuracy_Distance>");
            }
            sb.AppendLine("\t</HardPoint>");
        }
        sb.AppendLine();
        sb.AppendLine("</HardPoints>");
        return sb.ToString();
    }

    /// <summary>World aim direction of a bone (local +X, the axis EaW hardpoint and fire bones point along).</summary>
    public static Vector3 AimDirection(Matrix4x4 world)
    {
        var x = new Vector3(world.M11, world.M12, world.M13);
        return x.LengthSquared() > 1e-12f ? Vector3.Normalize(x) : Vector3.UnitX;
    }
}
