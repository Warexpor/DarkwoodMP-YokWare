using System.Text.RegularExpressions;
using DWMPHorde;
using Xunit;

namespace DarkwoodMP.PathB.Tests;

/// <summary>
/// Product-wide bans and identity checks. Behaviour is covered by the round-trip, policy and
/// patch-rule tests; this file only holds rules that apply to the whole source tree, so a rename
/// or a moved line never breaks it.
/// </summary>
public class ProductInvariantTests
{
    private static readonly Lazy<(string RelPath, string[] Lines)[]> CachedSources = new(LoadSources);

    private static (string RelPath, string[] Lines)[] LoadSources()
    {
        var list = new List<(string, string[])>();
        string sep = Path.DirectorySeparatorChar.ToString();
        string objSeg = sep + "obj" + sep;
        string binSeg = sep + "bin" + sep;
        string thirdPartySeg = sep + "ThirdParty" + sep;
        foreach (string f in Directory.EnumerateFiles(TestPaths.ModDir, "*.cs", SearchOption.AllDirectories))
        {
            if (f.Contains(objSeg, StringComparison.Ordinal)
                || f.Contains(binSeg, StringComparison.Ordinal)
                || f.Contains(thirdPartySeg, StringComparison.Ordinal))
                continue;
            list.Add((Path.GetRelativePath(TestPaths.ModDir, f), File.ReadAllLines(f)));
        }
        return list.ToArray();
    }

    /// <summary>Lines of code only (comments and doc comments dropped).</summary>
    private static IEnumerable<(string File, string Line)> CodeLines()
    {
        foreach (var (rel, lines) in CachedSources.Value)
        {
            for (int i = 0; i < lines.Length; i++)
            {
                string t = lines[i].TrimStart();
                if (t.StartsWith("//", StringComparison.Ordinal)
                    || t.StartsWith("*", StringComparison.Ordinal)
                    || t.StartsWith("/*", StringComparison.Ordinal))
                    continue;
                yield return (rel, t);
            }
        }
    }

    [Fact]
    public void PluginInfo_IsYokWarePathB()
    {
        Assert.Equal("com.yokware.branch", PluginInfo.Guid);
        Assert.Equal("YokWare Branch", PluginInfo.Name);
        Assert.Contains("Horde", PluginInfo.Description);
    }

    [Fact]
    public void ApplyGuards_AreClasses_NotStructs()
    {
        // `using (new SomeGuard())` on a struct with a parameterless ctor compiles to initobj on
        // older compilers/runtimes: the ctor never runs and the guard never engages.
        var rx = new Regex(@"\bstruct\s+\w*Guard\b", RegexOptions.Compiled);
        var hits = CodeLines()
            .Where(l => l.Line.Contains("IDisposable", StringComparison.Ordinal) && rx.IsMatch(l.Line))
            .Select(l => l.File + ": " + l.Line)
            .ToList();
        Assert.True(hits.Count == 0, "disposable guard structs:\n" + string.Join("\n", hits));
    }

    [Fact]
    public void HotPath_NoAllocatingOverlapSphere()
    {
        var hits = CodeLines()
            .Where(l => l.Line.Contains("Physics.OverlapSphere(", StringComparison.Ordinal))
            .Select(l => l.File + ": " + l.Line)
            .ToList();
        Assert.True(hits.Count == 0, "Allocating Physics.OverlapSphere still present (use NonAlloc):\n" + string.Join("\n", hits));
    }

    [Fact]
    public void CharacterTracker_HasNoAllocatingGetAll()
    {
        var hits = CodeLines()
            .Where(l => l.Line.Contains("CharacterTracker.GetAll(", StringComparison.Ordinal)
                || l.Line.Contains("public static Character[] GetAll()", StringComparison.Ordinal))
            .Select(l => l.File + ": " + l.Line)
            .ToList();
        Assert.True(hits.Count == 0, "allocating CharacterTracker.GetAll:\n" + string.Join("\n", hits));
    }

    [Fact]
    public void Domains_DoNotExtendLanNetworkManager()
    {
        // Domain code talks to the network manager; it does not add partial slices to it.
        var rx = new Regex(@"\bpartial\s+class\s+LanNetworkManager\b", RegexOptions.Compiled);
        string domainsPrefix = "Domains" + Path.DirectorySeparatorChar;
        var hits = CachedSources.Value
            .Where(s => s.RelPath.StartsWith(domainsPrefix, StringComparison.Ordinal)
                && s.Lines.Any(l => rx.IsMatch(l)))
            .Select(s => s.RelPath)
            .ToList();
        Assert.True(hits.Count == 0, "LanNetworkManager partials under Domains/: " + string.Join(", ", hits));
    }

    [Fact]
    public void NoVersionOrBatchNarrationInCodeComments()
    {
        // History belongs in git and the CHANGELOG; comments explain the code as it is.
        var rx = new Regex(@"\b0\.[789]\.\d+\b|\bBatch \d+\b", RegexOptions.Compiled);
        var hits = new List<string>();
        foreach (var (rel, lines) in CachedSources.Value)
        {
            for (int i = 0; i < lines.Length; i++)
            {
                string t = lines[i].TrimStart();
                if (!t.StartsWith("//", StringComparison.Ordinal))
                    continue;
                if (rx.IsMatch(t))
                    hits.Add(rel + ": " + t);
            }
        }
        Assert.True(hits.Count == 0, hits.Count + " comment(s) narrate versions/batches:\n" + string.Join("\n", hits.Take(40)));
    }
}
