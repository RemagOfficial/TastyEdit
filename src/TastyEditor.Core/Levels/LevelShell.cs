using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace TastyEditor.Core.Levels;

/// <summary>A level's playfield rectangle, in world units: the four engine edges that bound the
/// space the goo grows inside. Read / written by <see cref="LevelShell"/>; the width and height the
/// user thinks of as "how big the level is" are simply <c>Right - Left</c> and <c>Bottom - Top</c>.</summary>
public readonly record struct LevelEdges(double Left, double Top, double Right, double Bottom)
{
    public double Width => Right - Left;
    public double Height => Bottom - Top;
}

/// <summary>Reads and writes a <c>.bin</c> level's playfield bounds. The engine does NOT store a
/// stage's size in the <c>.bin</c> (its codec is fully consumed by the header + four sections) nor in
/// the multilevel XML (which only carries the goal attributes and the stage's placement / zoom /
/// trigger area). It lives in the level's own sidecar shell — a <c>&lt;level&gt;</c> XML with the
/// same stem sitting next to the <c>.bin</c> — as the four root attributes
/// <c>edgeleft / edgetop / edgeright / edgebottom</c>.
///
/// <para>An edit is a targeted attribute rewrite: only the four values change, everything else in the
/// shell (sidescroll, waterlevel, growthrate, the <c>&lt;elementengine&gt;</c> layer tree, goostart)
/// stays byte-identical, so a file we never touch replays untouched. The values are re-emitted in the
/// game's own scientific spelling (<see cref="MultiLevel.Sci"/>, e.g. <c>-1.600000e+003</c>) so a
/// round-trip against a shipped shell is minimal. This mirrors the proven reference recipe in
/// <c>tb editor/tbeditor.py</c> (<c>_read_edges</c> / <c>_persist_edges</c>), differing only in
/// keeping the shipped float format rather than fixed notation.</para></summary>
public static class LevelShell
{
    // Schema order of the four edge attributes on the shell's root <level>.
    private static readonly string[] Keys = ["edgeleft", "edgetop", "edgeright", "edgebottom"];

    // <key>="[-+0-9.eE]+" — the same tolerant number match the reference editor uses; the key prefix
    // makes each match unique to its own attribute so a whole-string Replace never spills across two.
    private static Regex Attr(string key) =>
        new(Regex.Escape(key) + @"=""([-+0-9.eE]+)""", RegexOptions.Compiled);

    /// <summary>The sidecar shell path for a level: same folder, same stem, <c>.xml</c>. Accepts a
    /// full <c>.bin</c> path or a bare stage name resolved against <paramref name="levelsDir"/>.</summary>
    public static string ShellPath(string levelsDir, string stageNameOrPath)
    {
        // A stage is referenced by name (no extension); a caller may also hand us a real file path.
        string name = Path.GetFileNameWithoutExtension(stageNameOrPath);
        return Path.Combine(levelsDir, name + ".xml");
    }

    /// <summary>Read the four edges from a shell. Returns false when the file is missing or does not
    /// carry all four numeric attributes, leaving <paramref name="edges"/> undefined — a shell written
    /// by another tool may omit them, in which case the caller offers no editable values.</summary>
    public static bool TryRead(string shellPath, out LevelEdges edges)
    {
        edges = default;
        if (string.IsNullOrEmpty(shellPath) || !File.Exists(shellPath)) return false;
        string t;
        try { t = File.ReadAllText(shellPath); }
        catch { return false; }

        double[] v = new double[4];
        for (int i = 0; i < 4; i++)
        {
            var m = Attr(Keys[i]).Match(t);
            if (!m.Success ||
                !double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]))
                return false;
        }
        edges = new LevelEdges(v[0], v[1], v[2], v[3]);
        return true;
    }

    /// <summary>Rewrite the four edge attributes in place, preserving the rest of the shell verbatim.
    /// An attribute whose value is unchanged keeps its ORIGINAL text (shells mix scientific and fixed
    /// notation — <c>-1.600000e+003</c> and <c>-1600.000000</c> both occur — so reformatting an untouched
    /// edge would be needless drift); only edges that actually move are re-emitted in the game's
    /// scientific spelling. Fails (with a user-readable <paramref name="error"/>) when the shell is
    /// missing, unreadable, or lacks one of the attributes — it never creates a partial shell.</summary>
    public static bool TryWrite(string shellPath, LevelEdges edges, out string error)
    {
        error = "";
        if (string.IsNullOrEmpty(shellPath) || !File.Exists(shellPath))
        { error = "No level shell (.xml) exists for this stage, so there are no bounds to edit."; return false; }

        string t;
        try { t = File.ReadAllText(shellPath); }
        catch (Exception ex) { error = ex.Message; return false; }

        double[] want = { edges.Left, edges.Top, edges.Right, edges.Bottom };
        for (int i = 0; i < 4; i++)
        {
            var m = Attr(Keys[i]).Match(t);
            if (!m.Success) { error = $"The shell has no {Keys[i]} attribute to update."; return false; }
            // Unchanged value: leave the original spelling untouched so an edit to one edge cannot
            // silently reformat the other three (keeps an untouched shell byte-for-byte identical).
            double cur = double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var cv)
                ? cv : double.NaN;
            if (cur == want[i]) continue;
            t = t.Replace(m.Value, $"{Keys[i]}=\"{MultiLevel.Sci(want[i])}\"");
        }

        try { File.WriteAllText(shellPath, t, new UTF8Encoding(false)); }
        catch (Exception ex) { error = ex.Message; return false; }
        return true;
    }
}
