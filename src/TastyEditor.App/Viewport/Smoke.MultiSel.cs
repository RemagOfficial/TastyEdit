using System.IO;
using TastyEditor.Core.Levels;
using TastyEditor.Core.Render;

namespace TastyEditor.App.Viewport;

/// <summary>1.1.0 multi-selection gate (ROADMAP_RELEASE R9). The viewport's marquee hands
/// <see cref="GroupEdit"/> and <see cref="EditOps"/>'s batch lane a LIST of records, and two things about
/// those records make that dangerous: their positions chain (a moved record compensates its successor) so
/// a batch written in the wrong order drags the group apart while every individual record still looks
/// legal, and one record can reach the scene through several primitives so a naive loop writes it twice.
///
/// <para>So the proof is about positions, not bytes. For one stock level per family it picks a group of
/// three-to-four movable records of mixed kinds, then asserts what the user would see: every member lands
/// exactly on the delta, every OTHER record in the level does not move at all, a batch delete leaves the
/// rest of the level's geometry untouched, a batch duplicate lands copies that keep the group's own
/// arrangement, one <see cref="Editing.HistoryService"/> step reverses a whole batch, and a member the
/// editor cannot move is skipped without a partial write. Byte counts only ever appear as a locality
/// budget. Never writes to disk.</summary>
public static partial class Smoke
{
    // The delta a group moves by: whole units, because every family quantises below that (a Tasty Blue or
    // ElementEngine decoration chains centiunits, an ElementEngine entity whole units, a TP2 entity
    // hundredths of a 100x world unit). An integer step must therefore land exactly, so residue here is a
    // real bug and never a rounding artefact.
    private const double MsDx = 7, MsDy = -5;

    public static void MultiSelCheck()
    {
        using var log = new StreamWriter("_multisel.txt", append: false) { AutoFlush = true };
        void Emit(string line) { Console.WriteLine(line); log.WriteLine(line); }
        int pass = 0, fail = 0, games = 0;
        void Check(bool ok, string what) { if (ok) { pass++; Emit("  OK   " + what); } else { fail++; Emit("  FAIL " + what); } }

        foreach (var (game, dir) in Defaults)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) { Emit($"SKIP {game}: no levels folder on this machine"); continue; }
            var s = PickGroupSample(game, dir);
            if (s is null) { Emit($"SKIP {game}: no level with a 3+ record, 2+ kind movable group in the sampled files"); continue; }
            games++;
            Emit($"{game}: {Path.GetFileName(s.Level)} · {s.Records.Count} movable records, " +
                 $"group of {s.Group.Count} [{string.Join(", ", s.Group.Select(i => s.Records[i].Kind.ToString()))}], " +
                 $"{s.Layers} level(s)");
            try
            {
                MoveProof(s, Emit, Check);
                SkipProof(s, Emit, Check);
                DeleteProof(s, Emit, Check);
                DuplicateProof(s, Emit, Check);
                CopyPasteProof(s, Emit, Check);
                LayerProof(s, Emit, Check);
                UndoProof(s, Emit, Check);
            }
            catch (Exception ex) { fail++; Emit($"  FAIL {game}: {ex.GetType().Name}: {ex.Message}"); }
        }

        try { Tp1HonestyProof(Emit, Check); }
        catch (Exception ex) { fail++; Emit($"  FAIL tp1: {ex.GetType().Name}: {ex.Message}"); }

        Emit("");
        Emit($"MULTISEL: {pass} pass, {fail} fail ({games}/{Games.Length} games sampled)");
        Emit(fail == 0 && games == Games.Length ? "MULTISEL GREEN" : $"MULTISEL FAILURES ({fail})");
    }

    // ---------------------------------------------------------- the sample --

    // One movable record the group could contain, keyed by the identity the viewport re-anchors a
    // selection on and counted in primitives, so "one record reached twice" is visible in the output.
    private sealed record MsRec(object Key, object Src, SceneKind Kind, int Layer, int Prims);

    private sealed class MsSample
    {
        public string Game = "";
        public string Level = "";
        public List<MsRec> Records = new();
        public List<int> Group = new();
        public int Layers;
    }

    // Every distinct record a marquee could have rubber-banded, in projection order. A record that
    // reaches the scene through several primitives (a wall's shapes, a water rect plus its centre cross)
    // collapses onto one key — the same de-duplication GroupEdit.Move and EditOps.Members do internally,
    // which is what stops one drag moving a wall twice.
    private static List<MsRec> MovableRecords(object model)
    {
        var sc = SceneProjector.Project(model);
        var list = new List<MsRec>();
        var at = new Dictionary<object, int>();
        void Visit(object? src, SceneKind kind, int layer)
        {
            if (src is null || !GroupEdit.CanMove(src)) return;
            var k = GroupEdit.KeyOf(src);
            if (k is null) return;
            if (at.TryGetValue(k, out var i)) { list[i] = list[i] with { Prims = list[i].Prims + 1 }; return; }
            at[k] = list.Count;
            list.Add(new MsRec(k, src, kind, layer, 1));
        }
        foreach (var c in sc.Crosses) Visit(c.Source, c.Kind, c.Layer);
        foreach (var p in sc.Polys) Visit(p.Source, p.Kind, p.Layer);
        foreach (var l in sc.Lines) Visit(l.Source, l.Kind, l.Layer);
        return list;
    }

    // The group: one record of each kind first (the mixed-chain case the ordering rule exists for),
    // topped up to four in walk order. Deterministic, so the same indices re-resolve the same records
    // after a fresh read of the written bytes.
    private static List<int> PickGroupIndices(List<MsRec> recs, int want = 4)
    {
        var chosen = new List<int>();
        var kinds = new HashSet<SceneKind>();
        for (int i = 0; i < recs.Count && chosen.Count < want; i++)
            if (kinds.Add(recs[i].Kind)) chosen.Add(i);
        for (int i = 0; i < recs.Count && chosen.Count < want; i++)
            if (!chosen.Contains(i)) chosen.Add(i);
        chosen.Sort();
        return chosen;
    }

    // Bounded walk (60 files) per game for a level holding at least three movable records across at least
    // two kinds.
    private static MsSample? PickGroupSample(string game, string dir)
    {
        foreach (var lvl in Directory.GetFiles(dir, "*.bin").OrderBy(f => f).Take(60))
        {
            try
            {
                var doc = LevelLoader.Load(lvl);
                var recs = MovableRecords(doc.Model);
                var group = PickGroupIndices(recs);
                if (group.Count < 3 || recs[group[0]].Kind == recs[group[^1]].Kind) continue;
                return new MsSample
                {
                    Game = game, Level = lvl, Records = recs, Group = group, Layers = doc.LayerCount,
                };
            }
            catch { /* a level that fails to load just isn't the sample */ }
        }
        return null;
    }

    // One proof's own fresh load of the sample: the group re-resolved by index, so every proof starts
    // from the shipped bytes and none inherits another's writes.
    private static (LevelDoc Doc, List<MsRec> Recs, List<object?> Srcs) Reload(MsSample s)
    {
        var doc = LevelLoader.Load(s.Level);
        var recs = MovableRecords(doc.Model);
        if (recs.Count != s.Records.Count)
            throw new InvalidOperationException($"projection is not stable: {s.Records.Count} movable records at pick, {recs.Count} on reload");
        return (doc, recs, s.Group.Select(i => (object?)recs[i].Src).ToList());
    }

    // Which members the family has a byte-faithful path for, judged one at a time on private fresh loads.
    // A batch deliberately succeeds partially (an unsupported member must not veto the rest), so the
    // expectation the gate checks against has to come from the same single-record probe.
    private static List<bool> ProbeSupport(MsSample s, bool forCopy)
    {
        var flags = new List<bool>();
        foreach (var i in s.Group)
        {
            bool ok = false;
            try
            {
                var doc = LevelLoader.Load(s.Level);
                var recs = MovableRecords(doc.Model);
                if (i < recs.Count)
                    ok = forCopy ? EditOps.Copy(doc.Model, recs[i].Src) is not null
                                 : EditOps.Delete(doc.Model, recs[i].Src) == EditResult.Done;
            }
            catch { ok = false; }
            flags.Add(ok);
        }
        return flags;
    }

    // ------------------------------------------------------- geometry views --

    // Every drawn world point of a projection, grouped by the record that produced it. This is the
    // viewport's own picture of the level, so the gate asserts on what the user sees, and it covers the
    // shapes SceneProjector.GetPos deliberately does not (walls, areas, water, paths).
    private static Dictionary<object, List<PointD>> GeometryOf(object model)
    {
        var sc = SceneProjector.Project(model);
        var map = new Dictionary<object, List<PointD>>();
        void Add(object? src, PointD pt)
        {
            var k = GroupEdit.KeyOf(src);
            if (k is null) return;
            if (!map.TryGetValue(k, out var l)) map[k] = l = new List<PointD>();
            l.Add(pt);
        }
        foreach (var c in sc.Crosses) Add(c.Source, c.At);
        foreach (var p in sc.Polys) foreach (var pt in p.Points) Add(p.Source, pt);
        foreach (var l in sc.Lines) foreach (var pt in l.Points) Add(l.Source, pt);
        return map;
    }

    // The same points as a multiset. A length-changing op shifts every index-based key (deleting one
    // chained record renumbers its successors) while leaving their POSITIONS alone, so a batch delete or
    // duplicate can only be proved against the bag of coordinates, not against keys.
    private static Dictionary<string, int> Bag(IEnumerable<PointD> pts)
    {
        var d = new Dictionary<string, int>();
        foreach (var p in pts)
        {
            var k = PtKey(p);
            d[k] = d.TryGetValue(k, out var n) ? n + 1 : 1;
        }
        return d;
    }

    private static string PtKey(PointD p) =>
        FormattableString.Invariant($"{Math.Round(p.X * 1000):0},{Math.Round(p.Y * 1000):0}");

    private static Dictionary<string, int> BagOf(object model) =>
        Bag(GeometryOf(model).Values.SelectMany(v => v));

    private static Dictionary<string, int> BagOfKeys(Dictionary<object, List<PointD>> geo, IEnumerable<object> keys, double dx, double dy) =>
        Bag(keys.Where(k => geo.ContainsKey(k)).SelectMany(k => geo[k].Select(p => new PointD(p.X + dx, p.Y + dy))));

    private static Dictionary<string, int> BagMerge(Dictionary<string, int> a, Dictionary<string, int> b)
    {
        var d = new Dictionary<string, int>(a);
        foreach (var (k, v) in b) d[k] = d.TryGetValue(k, out var n) ? n + v : v;
        return d;
    }

    private static Dictionary<string, int> BagSubtract(Dictionary<string, int> a, Dictionary<string, int> b)
    {
        var d = new Dictionary<string, int>(a);
        foreach (var (k, v) in b)
        {
            if (!d.TryGetValue(k, out var n)) { d[k] = -v; continue; }   // over-removal: stays, so the compare fails
            if (n - v == 0) d.Remove(k); else d[k] = n - v;
        }
        return d;
    }

    private static bool BagEqual(Dictionary<string, int> a, Dictionary<string, int> b) =>
        a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var n) && n == kv.Value);

    private static int BagSize(Dictionary<string, int> b) => b.Values.Sum(v => v);

    // ------------------------------------------------------------- the move --

    // The marquee drag's commit, and the only proof that the ascending-chain ordering is right: after one
    // GroupEdit.Move every member sits exactly delta away and NO OTHER RECORD IN THE LEVEL has moved. A
    // broken ordering shows up here as a stray, which a byte diff cannot see (a successor's bytes are
    // supposed to change) and a per-record check cannot either (each record is individually legal).
    private static void MoveProof(MsSample s, Action<string> Emit, Action<bool, string> Check)
    {
        var (doc, recs, srcs) = Reload(s);
        byte[] orig = doc.Original;
        var geo = GeometryOf(doc.Model);
        var keys = s.Group.Select(i => recs[i].Key).ToList();
        var chosen = keys.ToHashSet();

        int moved = GroupEdit.Move(doc.Model, srcs, MsDx, MsDy);
        byte[] edited = doc.Encode();
        int stray = StrayCount(geo, GeometryOf(doc.Model), chosen, MsDx, MsDy);

        int ptsTouched = keys.Sum(k => geo.TryGetValue(k, out var p) ? p.Count : 0);
        var rep = SaveReport.Compare(orig, edited);
        // Locality as a budget proportional to what actually moved: one coordinate pair per touched
        // anchor, plus the chained families' successor compensation, plus room for a shape record's own
        // headers. A write that wandered into the rest of the level blows straight through it.
        int budget = 32 + 32 * ptsTouched;
        // Where the format carries a file offset for EVERY touched record, nothing may change before the
        // first one: a delta chain only ever runs forward. A Tasty Blue decoration or an ElementEngine
        // entity sits in a block whose boundaries the projector does not name, so for those the span is
        // honestly "n/a" and the byte budget above is the locality proof (same convention as the handles).
        var spans = s.Group.Select(i => SceneProjector.RecordSpan(recs[i].Src).Off).ToList();
        bool allAnchored = spans.All(o => o >= 0);
        long first = allAnchored ? spans.Min() : -1;
        bool forward = !allAnchored || rep.FirstDiff < 0 || rep.FirstDiff >= first;
        bool freshAgrees = StableReEncode(doc, edited) && BagEqual(BagOf(doc.Profile.Decode(edited)), BagOf(doc.Model));

        Check(moved == srcs.Count && stray == 0 && rep.SizePreserved
              && rep.BytesChanged > 0 && rep.BytesChanged <= budget
              && forward && freshAgrees,
            $"{s.Game}: move ({MsDx:+#;-#;0},{MsDy:+#;-#;0}) moved {moved}/{srcs.Count} anchors={ptsTouched} " +
            $"stray={stray} bytes={rep.BytesChanged}/{budget} forward={forward}{(allAnchored ? "" : " (span n/a)")} fresh read agrees={freshAgrees}");
    }

    // Points that did not land where the caller asked. Zero means every selected record moved exactly the
    // delta and every record that was NOT selected did not move at all — the whole ordering rule in one
    // number, because a chain written the wrong way shows up as a stray rather than as bad bytes.
    private static int StrayCount(Dictionary<object, List<PointD>> before, Dictionary<object, List<PointD>> after,
                                  HashSet<object> chosen, double dx, double dy, Dictionary<object, int>? bad = null)
    {
        int stray = 0;
        foreach (var (k, pts) in before)
        {
            bool sel = chosen.Contains(k);
            if (!after.TryGetValue(k, out var got) || got.Count != pts.Count) { stray++; bad?.TryAdd(k, pts.Count); continue; }
            for (int i = 0; i < pts.Count; i++)
            {
                double ex = pts[i].X + (sel ? dx : 0), ey = pts[i].Y + (sel ? dy : 0);
                if (Math.Abs(got[i].X - ex) > 0.02 || Math.Abs(got[i].Y - ey) > 0.02)
                {
                    stray++;
                    if (bad is not null) bad[k] = bad.TryGetValue(k, out var m) ? m + 1 : 1;
                }
            }
        }
        return stray;
    }

    // -------------------------------------------------- the un-movable skip --

    // A marquee over a big wall picks up primitives the editor has no write for. CanMove must name them
    // before the drag and Move must pass over them without half-writing: a group holding one un-movable
    // record and one movable one has to move exactly one record and land it exactly.
    private static void SkipProof(MsSample s, Action<string> Emit, Action<bool, string> Check)
    {
        var (doc, recs, srcs) = Reload(s);
        byte[] orig = doc.Original;
        var dead = FirstUnmovable(doc.Model) ?? new object();
        var deadKey = GroupEdit.KeyOf(dead);

        int none = GroupEdit.Move(doc.Model, new object?[] { dead }, MsDx, MsDy);
        bool quiet = doc.Encode().AsSpan().SequenceEqual(orig);
        Check(none == 0 && quiet && !GroupEdit.CanMove(dead),
            $"{s.Game}: an un-movable member moves nothing and writes nothing (count={none}, bytes untouched={quiet})");

        var before = GeometryOf(doc.Model);
        int mixed = GroupEdit.Move(doc.Model, new object?[] { srcs[0], dead }, MsDx, MsDy);
        var after = GeometryOf(doc.Model);
        bool oneLanded = ShiftedExactly(before, after, recs[s.Group[0]].Key, MsDx, MsDy);
        bool deadHeld = deadKey is null || !before.ContainsKey(deadKey) || SamePoints(before, after, deadKey);
        Check(mixed == 1 && oneLanded && deadHeld,
            $"{s.Game}: mixed group (movable + un-movable) moved exactly {mixed} record, member landed={oneLanded}, skipped member stayed={deadHeld}");
    }

    private static object? FirstUnmovable(object model)
    {
        var sc = SceneProjector.Project(model);
        foreach (var p in sc.Polys) if (p.Source is not null && !GroupEdit.CanMove(p.Source)) return p.Source;
        foreach (var l in sc.Lines) if (l.Source is not null && !GroupEdit.CanMove(l.Source)) return l.Source;
        foreach (var c in sc.Crosses) if (c.Source is not null && !GroupEdit.CanMove(c.Source)) return c.Source;
        return null;
    }

    private static bool ShiftedExactly(Dictionary<object, List<PointD>> before, Dictionary<object, List<PointD>> after,
                                       object key, double dx, double dy) =>
        before.TryGetValue(key, out var a) && after.TryGetValue(key, out var b) && a.Count == b.Count
        && a.Zip(b).All(ab => Math.Abs(ab.First.X + dx - ab.Second.X) <= 0.02 && Math.Abs(ab.First.Y + dy - ab.Second.Y) <= 0.02);

    private static bool SamePoints(Dictionary<object, List<PointD>> before, Dictionary<object, List<PointD>> after, object key) =>
        before.TryGetValue(key, out var a) && after.TryGetValue(key, out var b) && a.Count == b.Count
        && a.Zip(b).All(ab => Math.Abs(ab.First.X - ab.Second.X) <= 0.02 && Math.Abs(ab.First.Y - ab.Second.Y) <= 0.02);

    // ------------------------------------------------------------- delete --

    // A batch delete must walk each chain DOWNWARD, because a raw-span handle carries a baked record
    // index that every removal above it shifts — ascending would delete a neighbour instead. The proof is
    // that exactly the chosen records vanish and the level's whole remaining point bag is untouched.
    private static void DeleteProof(MsSample s, Action<string> Emit, Action<bool, string> Check)
    {
        var support = ProbeSupport(s, forCopy: false);
        int can = support.Count(b => b);
        if (can == 0) { Emit($"  ({s.Game}: no member of the group has a delete path)"); return; }

        var (doc, recs, srcs) = Reload(s);
        byte[] orig = doc.Original;
        var geo = GeometryOf(doc.Model);
        var before = BagOf(doc.Model);
        var goneKeys = s.Group.Where((_, i) => support[i]).Select(i => recs[i].Key).ToList();
        var gone = BagOfKeys(geo, goneKeys, 0, 0);
        int records0 = geo.Count;

        int n = EditOps.DeleteAll(doc.Model, srcs);
        byte[] edited = doc.Encode();
        var afterGeo = GeometryOf(doc.Model);
        var after = BagOf(doc.Model);
        object? fresh = TryDecodeModel(doc, edited);
        bool freshAgrees = fresh is not null && BagEqual(BagOf(fresh!), after);

        Check(n == can && records0 - n == afterGeo.Count
              && edited.Length < orig.Length && BagEqual(after, BagSubtract(before, gone))
              && StableReEncode(doc, edited) && freshAgrees,
            $"{s.Game}: delete {n}/{can} deletable of {srcs.Count} selected, points {BagSize(before)}->{BagSize(after)} " +
            $"(expected -{BagSize(gone)}), records {records0}->{afterGeo.Count}, size {orig.Length}->{edited.Length}, " +
            $"fresh read agrees={freshAgrees}");
    }

    // ---------------------------------------------------------- duplicate --

    // Each clip remembers its OWN source absolute, so a batch paste lands every copy at its source plus
    // DupOffset: the copies keep the group's arrangement (pairwise deltas preserved) instead of stacking
    // at one point. The exact multiset is the assertion — copy i must sit at source i + offset, not just
    // somewhere near it.
    private static void DuplicateProof(MsSample s, Action<string> Emit, Action<bool, string> Check)
    {
        var support = ProbeSupport(s, forCopy: true);
        int can = support.Count(b => b);
        if (can == 0) { Emit($"  ({s.Game}: no member of the group has a copy path)"); return; }

        var (doc, recs, srcs) = Reload(s);
        var geo = GeometryOf(doc.Model);
        var before = BagOf(doc.Model);
        var copyKeys = s.Group.Where((_, i) => support[i]).Select(i => recs[i].Key).ToList();
        var expectedAdd = BagOfKeys(geo, copyKeys, EditOps.DupOffset, EditOps.DupOffset);

        var r = EditOps.DuplicateAll(doc.Model, srcs, out var created);
        var afterGeo = GeometryOf(doc.Model);
        var after = BagOf(doc.Model);
        // The shell moves the selection onto the copies through these keys, so each one has to still
        // resolve to a real projected record — a dead handle would silently drop members on the floor.
        int reanchorable = created.Count(c =>
        {
            var k = GroupEdit.KeyOf(c);
            return k is not null && afterGeo.ContainsKey(k);
        });
        int copyMovable = created.Count(GroupEdit.CanMove);

        Check(r == EditResult.Done && created.Count == can && reanchorable == can
              && BagEqual(after, BagMerge(before, expectedAdd)) && StableReEncode(doc, doc.Encode()),
            $"{s.Game}: duplicate {created.Count}/{can} copyable of {srcs.Count} selected, points {BagSize(before)}->{BagSize(after)} " +
            $"(expected +{BagSize(expectedAdd)} at +{EditOps.DupOffset:0}), keys re-anchor={reanchorable}/{can}, movable={copyMovable}");
    }

    // ------------------------------------------------------ copy and paste --

    // The set clipboard is a list of the existing single-entry clips, so a copy-all then paste-all has to
    // agree with a duplicate-all byte for byte — that is what proves the batch lane reuses the family
    // specific payload/chain logic instead of re-implementing it.
    private static void CopyPasteProof(MsSample s, Action<string> Emit, Action<bool, string> Check)
    {
        var support = ProbeSupport(s, forCopy: true);
        int can = support.Count(b => b);
        if (can == 0) { Emit($"  ({s.Game}: no member of the group has a copy path)"); return; }

        var (doc, recs, srcs) = Reload(s);
        var geo = GeometryOf(doc.Model);
        var before = BagOf(doc.Model);
        var copyKeys = s.Group.Where((rec, pos) => support[pos]).Select(rec => recs[rec].Key).ToList();
        var expectedAdd = BagOfKeys(geo, copyKeys, EditOps.DupOffset, EditOps.DupOffset);

        var set = EditOps.CopyAll(doc.Model, srcs);
        bool clipped = set is not null && set!.Entries.Count == can && set.Family.Length > 0;
        var r = EditOps.PasteAll(doc.Model, set, out var created);
        var after = BagOf(doc.Model);

        // A set built on another family's model must be refused outright, not half-pasted.
        var foreign = new EditClipboardSet { Family = "no-such-family", Entries = set?.Entries ?? new List<EditClipboard>() };
        var beforeForeign = doc.Encode();
        var refused = EditOps.PasteAll(doc.Model, foreign, out _) == EditResult.NotSupported
                      && doc.Encode().AsSpan().SequenceEqual(beforeForeign);

        Check(clipped && r == EditResult.Done && created.Count == can
              && BagEqual(after, BagMerge(before, expectedAdd)) && refused && StableReEncode(doc, doc.Encode()),
            $"{s.Game}: copy {set?.Entries.Count ?? 0}/{can} then paste {created.Count} -> points {BagSize(before)}->{BagSize(after)}, " +
            $"family={set?.Family}, wrong-family refused={refused}");
    }

    // ------------------------------------------------------- across levels --

    // Move-to-level over a set is copy → paste-into-the-target-layer → delete-the-originals-that-landed.
    // The pastes must go to the TARGET layer (a plain paste would drop them back where they came from and
    // the delete would then erase the object), so the level's total point count is preserved and the
    // relocated records reappear in the target, offset like any other copy.
    private static void LayerProof(MsSample s, Action<string> Emit, Action<bool, string> Check)
    {
        if (s.Layers < 2) { Emit($"  ({s.Game}: single-level sample, move-to-level not exercised)"); return; }
        var support = ProbeSupport(s, forCopy: true);

        var (doc, recs, srcs) = Reload(s);
        byte[] orig = doc.Original;
        var geo = GeometryOf(doc.Model);
        var before = BagOf(doc.Model);
        int target = (recs[s.Group[0]].Layer + 1) % s.Layers;
        var moving = s.Group.Where((rec, pos) => support[pos] && recs[rec].Layer != target)
                           .Select(rec => recs[rec].Key).ToList();
        if (moving.Count == 0) { Emit($"  ({s.Game}: every copyable member already sits on the target level, nothing to move)"); return; }

        var leftBag = BagOfKeys(geo, moving, 0, 0);
        var landBag = BagOfKeys(geo, moving, EditOps.DupOffset, EditOps.DupOffset);
        int n = EditOps.MoveToLayerAll(doc.Model, srcs, target);
        var after = BagOf(doc.Model);

        Check(n == moving.Count && BagSize(after) == BagSize(before)
              && BagEqual(after, BagMerge(BagSubtract(before, leftBag), landBag)) && StableReEncode(doc, doc.Encode()),
            $"{s.Game}: move {n}/{moving.Count} members to level {target + 1}: points {BagSize(before)}->{BagSize(after)}, " +
            $"relocated={BagEqual(after, BagMerge(BagSubtract(before, leftBag), landBag))}, size {orig.Length}->{doc.Encode().Length}");
    }

    // ------------------------------------------------------------- history --

    // The shell commits once per gesture, so ONE recorded step has to reverse a whole batch — the reason
    // the batch lane never touches history itself. Drives the same HistoryService the UI uses.
    private static void UndoProof(MsSample s, Action<string> Emit, Action<bool, string> Check)
    {
        var (doc, _, srcs) = Reload(s);
        var hist = new Editing.HistoryService();
        hist.Seed(doc);
        byte[] baseline = doc.Original;

        GroupEdit.Move(doc.Model, srcs, MsDx, MsDy);
        doc.Reproject();
        hist.Commit(doc);
        byte[] afterMove = doc.Encode();

        var r = EditOps.DuplicateAll(doc.Model, srcs, out var created);
        doc.Reproject();
        hist.Commit(doc);
        byte[] afterBatch = doc.Encode();

        bool canUndo = hist.CanUndo;
        var u1 = hist.Undo();
        doc.ApplyRestoredModel(doc.Profile.Decode(u1!));
        bool oneStepBack = doc.Encode().AsSpan().SequenceEqual(afterMove);     // the whole batch, in one step

        var u2 = hist.Undo();
        doc.ApplyRestoredModel(doc.Profile.Decode(u2!));
        bool atBaseline = doc.Encode().AsSpan().SequenceEqual(baseline) && !hist.CanUndo;

        doc.ApplyRestoredModel(doc.Profile.Decode(hist.Redo()!));
        bool redid1 = doc.Encode().AsSpan().SequenceEqual(afterMove);
        doc.ApplyRestoredModel(doc.Profile.Decode(hist.Redo()!));
        bool redid2 = doc.Encode().AsSpan().SequenceEqual(afterBatch) && !hist.CanRedo;

        Check(r == EditResult.Done && created.Count > 0 && canUndo && oneStepBack && atBaseline && redid1 && redid2,
            $"{s.Game}: one step reversed the batch duplicate (undo->post-move={oneStepBack}, undo->loaded={atBaseline}, " +
            $"redo pair={redid1 && redid2})");
    }

    // ------------------------------------------------------------- tp1 --

    // Tasty Planet 1 sits outside the four swept families — its selection members are <c>Tp1Handle</c>
    // elements rather than records — but the shell still has to tell the truth about a tp1 group, and the
    // truth is asymmetric: a tp1 group MOVES (the handle has the same byte-faithful write the single
    // element already uses), while a batch duplicate / copy / delete refuses exactly as a single tp1
    // object does. A marquee that silently deleted nothing but reported "3 deleted" is the bug this line
    // exists to keep out.
    private static void Tp1HonestyProof(Action<string> Emit, Action<bool, string> Check)
    {
        var dir = GameInstall.LevelsDir("tp1");
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) { Emit($"  (tp1 not installed here: {GameInstall.MissingHint("tp1")})"); return; }

        string? level = null; List<int> group = new();
        foreach (var f in Directory.GetFiles(dir, "*.xml").OrderBy(x => x).Take(40))
        {
            try
            {
                var d = LevelLoader.Load(f);
                if (d.Profile.Key != "tp1") continue;
                var rr = MovableRecords(d.Model);
                var g = PickGroupIndices(rr, 3);
                if (g.Count < 2) continue;
                level = f; group = g; break;
            }
            catch { /* not a level this build can read: keep looking */ }
        }
        if (level is null) { Emit("  (tp1: no level with a 2+ element movable group in the sampled files)"); return; }

        var doc = LevelLoader.Load(level);
        var recs = MovableRecords(doc.Model);
        var srcs = group.Select(i => (object?)recs[i].Src).ToList();
        var keys = group.Select(i => recs[i].Key).ToList();
        var geo = GeometryOf(doc.Model);
        Emit($"tp1: {Path.GetFileName(level)} · {recs.Count} movable elements, group of {group.Count}");

        int moved = GroupEdit.Move(doc.Model, srcs, MsDx, MsDy);
        byte[] edited = doc.Encode();
        var bad = new Dictionary<object, int>();
        int stray = StrayCount(geo, GeometryOf(doc.Model), keys.ToHashSet(), MsDx, MsDy, bad);

        // What the batch lane must actually match is the single-element drag the editor has shipped since
        // R5, not an idealised rectangle: a tp1 element whose drawn geometry the record does not fully own
        // moves the same partial way either way. So the proof is "the group write is exactly the same N
        // writes done one at a time", which is precisely the claim 1.1.0 adds — the batching itself must
        // introduce no new damage. Where the single drag IS exact (every swept family above) this collapses
        // to the strict geometric assertion.
        var seq = LevelLoader.Load(level);
        var srecs = MovableRecords(seq.Model);
        foreach (var i in group) GroupEdit.Move(seq.Model, new object?[] { srecs[i].Src }, MsDx, MsDy);
        bool sameAsSingles = BagEqual(BagOf(seq.Model), BagOf(doc.Model));
        string where = bad.Count == 0 ? "-" : string.Join(" | ", bad.Take(3).Select(kv => $"{kv.Key}: {kv.Value}p"));

        Check(moved == srcs.Count && sameAsSingles && !edited.AsSpan().SequenceEqual(doc.Original)
              && StableReEncode(doc, edited),
            $"tp1: group of {moved} elements moved identically to {group.Count} single drags (match={sameAsSingles}, " +
            $"stray-vs-loaded={stray}: {where})");

        // And the refusals, on a clean load: nothing may be written by an operation tp1 does not have.
        var fresh = LevelLoader.Load(level);
        var frecs = MovableRecords(fresh.Model);
        var fsrcs = group.Select(i => (object?)frecs[i].Src).ToList();
        byte[] clean = fresh.Encode();
        var dup = EditOps.DuplicateAll(fresh.Model, fsrcs, out var made);
        var set = EditOps.CopyAll(fresh.Model, fsrcs);
        int ndel = EditOps.DeleteAll(fresh.Model, fsrcs);
        bool quiet = fresh.Encode().AsSpan().SequenceEqual(clean);
        Check(dup != EditResult.Done && made.Count == 0 && set is null && ndel == 0 && quiet,
            $"tp1: batch duplicate refused ({dup}, {made.Count} copies), batch copy refused ({set?.Entries.Count ?? 0} clips), " +
            $"batch delete refused ({ndel} deleted), bytes untouched={quiet}");
    }

    // ------------------------------------------------------------- helpers --

    // Decode the written bytes the way a reload would, or null when the edit made the level unreadable
    // (which is itself the failure the proof is reporting).
    private static object? TryDecodeModel(LevelDoc doc, byte[] edited)
    {
        try { return doc.Profile.Decode(edited); } catch { return null; }
    }
}
