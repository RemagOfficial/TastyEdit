using System.IO;
using TastyEditor.Core.Levels;

namespace TastyEditor.App.Viewport;

public static partial class Smoke
{
    /// <summary>Headless proof of <see cref="LevelShell"/> — the multilevel panel's "Level bounds"
    /// writer, which edits where a stage's playfield size actually lives: the four
    /// <c>edgeleft / edgetop / edgeright / edgebottom</c> attributes on the level's own sidecar
    /// <c>.xml</c> shell (the file beside the <c>.bin</c>), NOT the .bin and NOT the multilevel.
    ///
    /// <para>For a sample of stock shells it asserts: (1) reading then writing the SAME edges back is
    /// byte-identical, so a shell the user never touches can never drift on save; (2) a grown write
    /// changes only edge-attribute lines (line count preserved, every other line untouched) and
    /// re-reads to the new rectangle; (3) the game's own scientific float spelling round-trips.
    /// It works on temp copies only and never writes a game file. Skips honestly when a family is not
    /// installed or carries no edge shells.</para></summary>
    public static void ShellBoundsCheck()
    {
        using var log = new StreamWriter("_shellbounds.txt", append: false) { AutoFlush = true };
        void Emit(string line) { Console.WriteLine(line); log.WriteLine(line); }

        static bool IsEdgeLine(string l) =>
            l.Contains("edgeleft") || l.Contains("edgetop") || l.Contains("edgeright") || l.Contains("edgebottom");

        int pass = 0, fail = 0, seen = 0;
        foreach (var game in new[] { "tb", "tp2" })
        {
            var dir = LevelsDirFor(game);
            if (dir.Length == 0 || !Directory.Exists(dir)) { Emit($"SKIP {game}: no levels dir"); continue; }

            foreach (var xml in Directory.GetFiles(dir, "*.xml").OrderBy(f => f))
            {
                if (seen >= 24) break;
                // A shell here means a file carrying all four numeric edge attributes; anything else
                // (medaltimes, multilevel XMLs, ...) simply does not read and is skipped.
                if (!LevelShell.TryRead(xml, out var e)) continue;
                seen++;
                string name = Path.GetFileName(xml);
                string tmp = Path.Combine(Path.GetTempPath(), "tpe_shell_" + name);
                try
                {
                    File.Copy(xml, tmp, overwrite: true);
                    string origRaw = File.ReadAllText(xml);

                    // (1) unchanged round trip must be byte-identical.
                    if (!LevelShell.TryWrite(tmp, e, out string err1))
                    { Emit($"FAIL {game} {name}: identity write errored: {err1}"); fail++; continue; }
                    if (File.ReadAllText(tmp) != origRaw)
                    { Emit($"FAIL {game} {name}: identity write changed the file"); fail++; continue; }

                    // (2) a grown write lands the new rect and re-reads to it.
                    var grown = new LevelEdges(e.Left - 100, e.Top - 50, e.Right + 100, e.Bottom + 50);
                    if (!LevelShell.TryWrite(tmp, grown, out string err2))
                    { Emit($"FAIL {game} {name}: grown write errored: {err2}"); fail++; continue; }
                    if (!LevelShell.TryRead(tmp, out var back)
                        || Math.Abs(back.Left - grown.Left) > 1e-3 || Math.Abs(back.Top - grown.Top) > 1e-3
                        || Math.Abs(back.Right - grown.Right) > 1e-3 || Math.Abs(back.Bottom - grown.Bottom) > 1e-3)
                    { Emit($"FAIL {game} {name}: grown edges did not round trip"); fail++; continue; }

                    // (3) only edge-attribute lines differ; no line was added, removed or reordered.
                    var a = origRaw.Replace("\r\n", "\n").Split('\n');
                    var b = File.ReadAllText(tmp).Replace("\r\n", "\n").Split('\n');
                    int diffLines = 0, nonEdge = 0;
                    if (a.Length == b.Length)
                        for (int i = 0; i < a.Length; i++)
                            if (a[i] != b[i]) { diffLines++; if (!IsEdgeLine(a[i])) nonEdge++; }
                    if (a.Length != b.Length)
                    { Emit($"FAIL {game} {name}: grown write changed the line count"); fail++; continue; }
                    if (diffLines == 0 || nonEdge != 0)
                    { Emit($"FAIL {game} {name}: touched {diffLines} lines ({nonEdge} non-edge)"); fail++; continue; }

                    pass++;
                }
                finally { try { File.Delete(tmp); } catch { /* temp cleanup is best-effort */ } }
            }
            if (seen >= 24) break;
        }

        if (seen == 0) { Emit("SHELLBOUNDS SKIP (no edge shells found on this machine)"); return; }
        Emit($"shells proven: {seen} · pass {pass} · fail {fail}");
        Emit(fail == 0 ? "SHELLBOUNDS GREEN" : $"SHELLBOUNDS FAILURES ({fail})");
    }
}
