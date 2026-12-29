using System.Numerics;

namespace AloCore;

/// <summary>
/// Several bones moved as one rigid group. Captures where they are at the start, so every step of a drag is applied
/// to the original positions and rounding errors do not add up.
/// </summary>
public sealed class BoneGroup
{
    readonly int _pivot;
    readonly Matrix4x4 _pivotStart;
    // parents before children: a world transform is stored relative to the parent, which has to be placed first
    readonly List<(int bone, Matrix4x4 start, bool moves)> _bones;

    /// <param name="bones">The bones to move.</param>
    /// <param name="pivot">The bone whose new transform <see cref="MoveTo"/> gets; one of <paramref name="bones"/>.</param>
    /// <param name="childrenStay">Children that are not in the group keep their place in the scene.</param>
    public BoneGroup(AloModel m, IReadOnlyCollection<int> bones, int pivot, bool childrenStay)
    {
        _pivot = pivot;
        _pivotStart = m.AbsoluteTransform(pivot);
        var group = new HashSet<int>(bones) { pivot };
        // a child of a moving bone follows it anyway; moving it again would move it twice
        var moving = childrenStay ? group : Topmost(m, group).ToHashSet();
        var staying = childrenStay ? moving.SelectMany(m.Children).Where(c => !group.Contains(c)).ToHashSet() : new HashSet<int>();
        _bones = moving.Select(b => (b, m.AbsoluteTransform(b), true))
            .Concat(staying.Select(b => (b, m.AbsoluteTransform(b), false)))
            .OrderBy(x => Depth(m, x.b)).ToList();
    }

    /// <summary>The bones without a parent, grandparent, ... that is in the list as well.</summary>
    public static List<int> Topmost(AloModel m, IReadOnlyCollection<int> bones) =>
        bones.Where(b => !bones.Any(other => other != b && m.IsAncestor(other, b))).ToList();

    static int Depth(AloModel m, int bone)
    {
        int depth = 0;
        for (int p = m.Bones[bone].Parent; p >= 0 && p < m.Bones.Count && depth < m.Bones.Count; p = m.Bones[p].Parent) depth++;
        return depth;
    }

    /// <summary>Puts the pivot bone at a world transform and carries the other bones along.</summary>
    public void MoveTo(AloModel m, Matrix4x4 pivotWorld)
    {
        var shift = pivotWorld.Translation - _pivotStart.Translation;
        var unturned = pivotWorld;
        unturned.Translation = _pivotStart.Translation;
        bool moveOnly = unturned == _pivotStart;
        var change = Matrix4x4.Identity;
        // a bone scaled to zero has no inverse; the group can still be moved with it, but not turned
        if (!moveOnly && Matrix4x4.Invert(_pivotStart, out var inverse)) change = inverse * pivotWorld;

        foreach (var (bone, start, moves) in _bones)
        {
            var world = start;
            if (moves && bone == _pivot) world = pivotWorld;
            else if (moves && moveOnly) world.Translation += shift;
            else if (moves) world = start * change;
            Editing.SetWorldTransform(m, bone, world);
        }
    }
}
