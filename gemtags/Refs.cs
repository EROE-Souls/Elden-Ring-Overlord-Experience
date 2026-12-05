using System.Text.RegularExpressions;
using SoulsFormats;

static class Refs
{
    // tagrefs <reg> <itembnd> <tagCsv|all>
    public static void Run(string[] a)
    {
        var reg = SFUtil.DecryptERRegulation(a[1]); var item = P.Fmgs(a[2]);
        HashSet<int> want = a[3] == "all" ? null : a[3].Split(',').Select(int.Parse).ToHashSet();
        var rx = new Regex("spEffect|SpEffect|refId|resident|replace|cycleOccurrence|Occurrence", RegexOptions.IgnoreCase);
        var rev = new Dictionary<int, List<(string p, int row, string f)>>();
        var parms = new Dictionary<string, PARAM>();
        foreach (var f in reg.Files.Where(f => f.Name.EndsWith(".param")))
        {
            var n = Path.GetFileNameWithoutExtension(f.Name); PARAM p; try { p = P.Param(reg, n); } catch { continue; }
            parms[n] = p;
            var cols = p.AppliedParamdef.Fields.Select((fd, i) => (fd, i)).Where(x => (x.fd.DisplayType == PARAMDEF.DefType.s32) && rx.IsMatch(x.fd.InternalName)).Select(x => x.fd.InternalName).ToHashSet();
            foreach (var r in p.Rows) foreach (var c in r.Cells) if (cols.Contains(c.Def.InternalName)) { int v = Convert.ToInt32(c.Value); if (v <= 0) continue; if (!rev.TryGetValue(v, out var l)) rev[v] = l = new(); l.Add((n, r.ID, c.Def.InternalName)); }
        }
        var sp = parms["SpEffectParam"];
        foreach (var r in sp.Rows)
        {
            var subs = new[] { "magicSubCategoryChange1", "magicSubCategoryChange2", "magicSubCategoryChange3" }.Select(f => Convert.ToInt32(P.V(r, f))).Where(x => x != 0).ToList();
            if (subs.Count == 0) continue; if (want != null && !subs.Any(want.Contains)) continue;
            Console.WriteLine($"SP {r.ID} subs[{string.Join(",", subs)}] {Brief(r)}");
            Walk(r.ID, rev, item, 1, new HashSet<int>());
        }
    }
    static string Brief(PARAM.Row r)
    {
        var keys = new[] { "physicsAttackPowerRate", "magicAttackPowerRate", "fireAttackPowerRate", "thunderAttackPowerRate", "darkAttackPowerRate", "staminaAttackRate", "stateInfo", "spCategory" };
        return string.Join(" ", keys.Select(k => (k, v: P.V(r, k))).Where(x => x.v.ToString() != "1" && x.v.ToString() != "0").Select(x => $"{x.k}={x.v}"));
    }
    static void Walk(int id, Dictionary<int, List<(string p, int row, string f)>> rev, Dictionary<string, FMG> item, int depth, HashSet<int> seen)
    {
        if (depth > 3 || !seen.Add(id) || !rev.TryGetValue(id, out var l)) return;
        foreach (var (p, row, f) in l.Take(20))
        {
            string txt = p switch
            {
                "EquipParamAccessory" => $"«{P.T(item, "AccessoryName", row)}» info: {P.T(item, "AccessoryInfo", row)}",
                "EquipParamProtector" => $"«{P.T(item, "ProtectorName", row)}» info: {P.T(item, "ProtectorInfo", row)}",
                "EquipParamGoods" => $"«{P.T(item, "GoodsName", row)}» info: {P.T(item, "GoodsInfo", row)}",
                "EquipParamWeapon" => $"«{P.T(item, "WeaponName", row)}»",
                "EquipParamGem" => $"«{P.T(item, "GemName", row)}»",
                "Magic" => $"«{P.T(item, "GoodsName", row)}» info: {P.T(item, "GoodsInfo", row)}",
                _ => ""
            };
            Console.WriteLine($"{new string(' ', depth * 3)}<- {p} {row}.{f} {txt?.Replace("\n", " ")}");
            if (p == "SpEffectParam") Walk(row, rev, item, depth + 1, seen);
        }
        if (l.Count > 20) Console.WriteLine($"{new string(' ', depth * 3)}... {l.Count} refs");
    }
}
