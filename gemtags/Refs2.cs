using System.Text.RegularExpressions;
using SoulsFormats;

static class Refs2
{
    // tagitems <reg> <itembnd> <tagCsv>
    public static void Run(string[] a)
    {
        var reg = SFUtil.DecryptERRegulation(a[1]); var item = P.Fmgs(a[2]);
        var want = a[3].Split(',').Select(int.Parse).ToList();
        var rx = new Regex("spEffect|SpEffect|refId|resident|replace|cycleOccurrence|Occurrence", RegexOptions.IgnoreCase);
        var rev = new Dictionary<int, List<(string p, PARAM.Row row, string f)>>();
        var parms = new Dictionary<string, PARAM>();
        foreach (var f in reg.Files.Where(f => f.Name.EndsWith(".param")))
        {
            var n = Path.GetFileNameWithoutExtension(f.Name); if (n.StartsWith("Npc") || n.StartsWith("Behavior") || n == "Bullet") continue;
            PARAM p; try { p = P.Param(reg, n); } catch { continue; }
            parms[n] = p;
            var cols = p.AppliedParamdef.Fields.Where(fd => fd.DisplayType == PARAMDEF.DefType.s32 && rx.IsMatch(fd.InternalName)).Select(fd => fd.InternalName).ToHashSet();
            foreach (var r in p.Rows) foreach (var c in r.Cells) if (cols.Contains(c.Def.InternalName)) { int v = Convert.ToInt32(c.Value); if (v <= 0) continue; if (!rev.TryGetValue(v, out var l)) rev[v] = l = new(); l.Add((n, r, c.Def.InternalName)); }
        }
        var sp = parms["SpEffectParam"];
        foreach (var tag in want)
        {
            Console.WriteLine($"######## TAG {tag}");
            var lines = new SortedSet<string>(); var sps = new List<int>();
            foreach (var r in sp.Rows)
            {
                var subs = new[] { "magicSubCategoryChange1", "magicSubCategoryChange2", "magicSubCategoryChange3" }.Select(f => Convert.ToInt32(P.V(r, f))).Where(x => x != 0).ToList();
                if (!subs.Contains(tag)) continue; sps.Add(r.ID);
                Walk(r.ID, rev, item, 0, new HashSet<int>(), lines, $"{r.ID}[{string.Join(",", subs)}]");
            }
            Console.WriteLine($"   SpEffects: {string.Join(" ", sps.Take(40))}{(sps.Count > 40 ? " …" + sps.Count : "")}");
            foreach (var l in lines) Console.WriteLine("   " + l);
        }
    }
    static void Walk(int id, Dictionary<int, List<(string p, PARAM.Row row, string f)>> rev, Dictionary<string, FMG> item, int depth, HashSet<int> seen, SortedSet<string> outp, string via)
    {
        if (depth > 4 || !seen.Add(id) || !rev.TryGetValue(id, out var l)) return;
        foreach (var (p, row, f) in l)
        {
            int rid = row.ID; string s = null;
            string Clean(string t) => t?.Replace("\n", " ").Trim();
            switch (p)
            {
                case "EquipParamAccessory": s = $"ACC {rid} «{P.T(item, "AccessoryName", rid)}»: {Clean(P.T(item, "AccessoryInfo", rid))} || {Clean(P.T(item, "AccessoryCaption", rid))?.Split("  ")[0]}"; break;
                case "EquipParamProtector": s = $"ARM {rid} «{P.T(item, "ProtectorName", rid)}»: {Clean(P.T(item, "ProtectorInfo", rid))}"; break;
                case "EquipParamGoods": s = $"GDS {rid} «{P.T(item, "GoodsName", rid)}»: {Clean(P.T(item, "GoodsInfo", rid))}"; break;
                case "Magic": s = $"MAG {rid} «{P.T(item, "GoodsName", rid)}»: {Clean(P.T(item, "GoodsInfo", rid))}"; break;
                case "EquipParamWeapon":
                    {
                        var msgs = new[] { "spEffectMsgId0", "spEffectMsgId1", "spEffectMsgId2" }.Select(m => Convert.ToInt32(P.V(row, m))).Where(m => m > 0).Select(m => Clean(P.T(item, "WeaponEffect", m))).Where(t => !string.IsNullOrEmpty(t));
                        s = $"WEP {rid} «{P.T(item, "WeaponName", rid)}»: {string.Join(" | ", msgs)}"; break;
                    }
                case "EquipParamGem": s = $"GEM {rid} «{P.T(item, "GemName", rid)}»"; break;
                case "SpEffectParam": Walk(rid, rev, item, depth + 1, seen, outp, via); continue;
                default: s = $"{p} {rid}.{f}"; break;
            }
            if (s != null && !s.Contains("«[ERROR]»") && !s.Contains("«»")) outp.Add(s + $"   <{via}.{f}>");
        }
    }
}
