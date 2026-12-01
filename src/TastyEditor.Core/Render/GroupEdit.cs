using System.Runtime.CompilerServices;
using TastyEditor.Core.Levels;

namespace TastyEditor.Core.Render;

/// <summary>Whole-selection writes for the multi-select viewport (1.1.0).
///
/// <para>A group move is <em>not</em> just "call the single-record writer N times". Two of the five
/// families store a record's position as a delta on its predecessor — a Tasty Blue decoration's
/// centiunit delta inside its layer's deco list (<see cref="TbEdit.MoveDeco"/>) and an
/// ElementEngine entity's whole-unit delta inside its section's opaque block
/// (<see cref="ElemEdit.MoveEntity"/>) — and each of those writers compensates the NEXT record so
/// everything after the moved one stays put. Applied in list order that is exactly right: a moved
/// record's own write cancels the compensation its predecessor just paid it, and only the first
/// unmoved successor keeps the shift. Applied in any other order the group drags itself apart,
/// which is why <see cref="Move"/> buckets members by owning chain and walks each bucket in
/// ascending record order.</para>
///
/// <para>Everything else is the lossless-encode contract the single-record lane already proves: this
/// only ever calls <see cref="SceneProjector.TryMoveEntity"/> /
/// <see cref="SceneProjector.MoveRecord"/>, so a group write touches the same bytes a per-object
/// write does, and a member the editor cannot move is skipped rather than half-written.</para></summary>
public static class GroupEdit
{
    /// <summary>Translate every movable member of a selection by the same world delta, writing each
    /// owning chain in the order that keeps unmoved records pinned. Returns how many records moved;
    /// 0 means the selection held nothing movable and the model is untouched.</summary>
    public static int Move(object? model, IReadOnlyList<object?> sources, double dx, double dy)
    {
        if (sources.Count == 0 || (dx == 0 && dy == 0)) return 0;

        // One record can project as several primitives (a wall's shapes), and the caller's set may
        // hold duplicates of them. Moving it twice would move it twice, so collapse on identity
        // while keeping the first-seen instance.
        var seen = new HashSet<object>();
        var members = new List<(object Src, object? Bucket, int Index)>();
        foreach (var s in sources)
        {
            if (s is null || !CanMove(s)) continue;
            if (!seen.Add(KeyOf(s)!)) continue;
            var (bucket, index) = Slot(model, s);
            members.Add((s, bucket, index));
        }
        if (members.Count == 0) return 0;

        // Ascending within a chain, chains themselves in any order (they cannot interact).
        int moved = 0;
        foreach (var grp in members.GroupBy(m => m.Bucket))
            foreach (var m in grp.OrderBy(m => m.Index))
                if (SceneProjector.TryMoveEntity(m.Src, dx, dy) || SceneProjector.MoveRecord(m.Src, dx, dy))
                    moved++;
        return moved;
    }

    /// <summary>The chain this record sits in, and its ordinal down that chain. The bucket is the
    /// list the delta chain runs through (a layer's deco list, or a raw-span section) so two records
    /// from different chains never sort against each other; records with no chain get their own
    /// bucket, which makes their order irrelevant. Public because <see cref="EditOps"/> orders a
    /// batch delete the other way round — descending, so a raw-span handle's index is still correct
    /// when its turn comes.</summary>
    /// <param name="model">The level the sources came from, used only to confirm a Tasty Blue deco's
    /// owner really is this model's layer list. A null model (a caller holding just the projected
    /// scene) is accepted: the deco then buckets by its own owner, which is the same list.</param>
    public static (object? Bucket, int Index) Slot(object? model, object source) => source switch
    {
        // Delta-chained: must be written in list order.
        TbDeco d when d.Owner is not null && model is TbLevel or null => (d.Owner.Decos, d.Owner.Decos.IndexOf(d)),
        DecoEditHandle dh => (dh.Sec, dh.RecIndex),
        EntityEditHandle eh => (eh.Sec, eh.RecIndex),

        // Absolute fields; the codec re-derives any chain on encode, so order is free.
        _ => (RuntimeHelpers.GetHashCode(source), 0),
    };

    /// <summary>True when a group move has a byte-faithful write for this record. Mirrors the two
    /// lanes the viewport already uses: a movable entity/deco (or tp1 element) through
    /// <see cref="SceneProjector.TryMoveEntity"/>, a shape/water/path record through
    /// <see cref="SceneProjector.MoveRecord"/>.</summary>
    public static bool CanMove(object? source) => source switch
    {
        null => false,
        _ when SceneProjector.IsMovable(source) => true,
        TbWall or TbDefinedArea or TbWater or TbPath => true,
        Tp2Wall or Tp2Path => true,
        ElemShapeEdit ee => ee.Ok,
        ElemPathEdit pe => pe.Ok,
        _ => false,
    };

    /// <summary>A selection member's identity, stable across a re-projection of the same model.
    ///
    /// <para>The typed families hand out the model's own record objects, which the projector keeps
    /// using after <c>Reproject()</c> (it re-reads the same model, so plain reference identity is
    /// both correct and — because these are classes without value equality — unambiguous). The
    /// raw-span families rebuild a fresh handle per projection, so those normalise to the record's
    /// real address: its section plus ordinal, which survives re-framing and cannot collide with a
    /// neighbour. Two decorations that happen to store identical bytes therefore stay distinct.</para></summary>
    public static object? KeyOf(object? source) => source switch
    {
        null => null,
        TbDeco d => (d.Owner, IndexOf(d)),
        DecoEditHandle dh => (dh.Sec, dh.RecIndex),
        EntityEditHandle eh => (eh.Sec, eh.RecIndex),
        ElemShapeEdit ee => (ee.Sec, ee.RecIndex),
        ElemPathEdit pe => (pe.Sec, pe.RecIndex),
        Tp1Handle t1 => (t1.Lv, string.Join(",", t1.Path)),
        _ => source,
    };

    private static int IndexOf(TbDeco d) => d.Owner?.Decos.IndexOf(d) ?? -1;
}
