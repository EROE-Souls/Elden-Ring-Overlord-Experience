using System.Text;
using SoulsFormats;

static class Skill
{
    // skilltags <reg> <taeDir> <itembnd> [saFilterCsv]
    public static void Run(string[] a)
    {
        var reg = SFUtil.DecryptERRegulation(a[1]);
        var gem = P.Param(reg, "EquipParamGem"); var sap = P.Param(reg, "SwordArtsParam"); var bpc = P.Param(reg, "BehaviorParam_PC");
        var atk = P.Param(reg, "AtkParam_Pc"); var bul = P.Param(reg, "Bullet");
        var item = P.Fmgs(a[3]);
        var atkD = atk.Rows.GroupBy(r => r.ID).ToDictionary(g => g.Key, g => g.First());
        var bulD = bul.Rows.GroupBy(r => r.ID).ToDictionary(g => g.Key, g => g.First());
        var saD = sap.Rows.GroupBy(r => r.ID).ToDictionary(g => g.Key, g => g.First());
        var idx = new Dictionary<(int, int), List<(int V, PARAM.Row r)>>();
        foreach (var r in bpc.Rows) { int p = r.ID / 100000000, v = (r.ID % 100000000) / 1000, j = r.ID % 1000; if (!idx.TryGetValue((p, j), out var l)) idx[(p, j)] = l = new(); l.Add((v, r)); }
        var filter = a.Length > 4 ? a[4].Split(',').Select(int.Parse).ToHashSet() : null;
        var taes = Directory.GetFiles(a[2], "*.tae").ToDictionary(f => Path.GetFileNameWithoutExtension(f).Split('_').Last(), f => f);
        var saList = gem.Rows.Where(r => r.ID >= 10000).Select(r => Convert.ToInt32(P.V(r, "swordArtsParamId"))).Where(x => x >= 0).Distinct().ToList();
        foreach (var sa in saList)
        {
            if (filter != null && !filter.Contains(sa)) continue;
            if (!saD.TryGetValue(sa, out var srow)) { Console.WriteLine($"## SA {sa}: no SwordArtsParam"); continue; }
            int n = Convert.ToInt32(P.V(srow, "swordArtsTypeNew")); string bank = "a" + (600 + n);
            Console.WriteLine($"## SA {sa} {P.T(item, "ArtsName", sa)}  typeNew={n} bank={bank}");
            if (!taes.TryGetValue(bank, out var tf)) { Console.WriteLine("   no TAE"); continue; }
            var tae = TAE.Read(tf);
            var judges = new SortedDictionary<int, SortedSet<long>>();
            foreach (var an in tae.Animations) foreach (var e in an.Events.Where(e => e.Type == 1 || e.Type == 2 || e.Type == 307 || e.Type == 304))
                {
                    var pb = e.GetParameterBytes(false); int off = e.Type == 304 ? 4 : 8; if (pb.Length < off + 4) continue; int j = BitConverter.ToInt32(pb, off); if (e.Type == 1 && BitConverter.ToInt32(pb, 0) == 64) continue;
                    if (!judges.TryGetValue(j, out var s)) judges[j] = s = new(); s.Add(an.ID);
                }
            var total = new Dictionary<string, SortedSet<int>>();
            foreach (var kv in judges)
            {
                int J = kv.Key; int p = J < 1000 ? 1 : J / 1000; int jj = J % 1000;
                idx.TryGetValue((p, jj), out var rows); rows ??= new();
                var byClass = new SortedDictionary<string, SortedSet<int>>();
                foreach (var (V, r) in rows)
                {
                    string cls = V == 0 ? "shared" : (V % 100 == 0 ? "cat" : "uniq");
                    var tags = Tags(r, atkD, bulD);
                    if (!byClass.TryGetValue(cls, out var s)) byClass[cls] = s = new(); foreach (var t in tags) s.Add(t);
                    if (!total.TryGetValue(cls, out var ts)) total[cls] = ts = new(); foreach (var t in tags) ts.Add(t);
                }
                string anims = string.Join(",", kv.Value.Take(6)) + (kv.Value.Count > 6 ? "…" : "");
                Console.WriteLine($"   J{J} rows={rows.Count} (V0:{rows.Count(x => x.V == 0)}) anims {anims}  " + string.Join("  ", byClass.Select(b => b.Key + "[" + string.Join(",", b.Value) + "]")));
            }
            Console.WriteLine("   TOTAL " + string.Join("  ", total.Select(b => b.Key + "[" + string.Join(",", b.Value) + "]")));
        }
    }

    public static IEnumerable<int> Tags(PARAM.Row bp, Dictionary<int, PARAM.Row> atkD, Dictionary<int, PARAM.Row> bulD)
    {
        int refType = Convert.ToInt32(P.V(bp, "refType")); int refId = Convert.ToInt32(P.V(bp, "refId"));
        var res = new HashSet<int>();
        if (refType == 0) AtkTags(refId, atkD, res);
        else if (refType == 1) BulTags(refId, atkD, bulD, res, 0);
        return res;
    }
    static void AtkTags(int id, Dictionary<int, PARAM.Row> atkD, HashSet<int> res)
    {
        if (id <= 0 || !atkD.TryGetValue(id, out var r)) return;
        foreach (var f in new[] { "subCategory1", "subCategory2", "subCategory3", "subCategory4" }) { int v = Convert.ToInt32(P.V(r, f)); if (v != 0) res.Add(v); }
    }
    static void BulTags(int id, Dictionary<int, PARAM.Row> atkD, Dictionary<int, PARAM.Row> bulD, HashSet<int> res, int depth)
    {
        if (id <= 0 || depth > 6 || !bulD.TryGetValue(id, out var r)) return;
        AtkTags(Convert.ToInt32(P.V(r, "atkId_Bullet")), atkD, res);
        BulTags(Convert.ToInt32(P.V(r, "HitBulletID")), atkD, bulD, res, depth + 1);
        BulTags(Convert.ToInt32(P.V(r, "intervalCreateBulletId")), atkD, bulD, res, depth + 1);
    }
}
