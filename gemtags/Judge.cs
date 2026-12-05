using SoulsFormats;
static class Judge
{
    // judge <reg> <J,J..> [vmin] [vmax]
    public static void Run(string[] a)
    {
        var reg = SFUtil.DecryptERRegulation(a[1]);
        var bpc = P.Param(reg, "BehaviorParam_PC"); var atk = P.Param(reg, "AtkParam_Pc"); var bul = P.Param(reg, "Bullet");
        var atkD = atk.Rows.GroupBy(r => r.ID).ToDictionary(g => g.Key, g => g.First()); var bulD = bul.Rows.GroupBy(r => r.ID).ToDictionary(g => g.Key, g => g.First());
        int vmin = a.Length > 3 ? int.Parse(a[3]) : 0, vmax = a.Length > 4 ? int.Parse(a[4]) : 99999;
        foreach (var J in a[2].Split(',').Select(int.Parse))
        {
            int p = J < 1000 ? 1 : J / 1000, jj = J % 1000;
            var groups = new SortedDictionary<string, List<int>>();
            foreach (var r in bpc.Rows)
            {
                if (r.ID / 100000000 != p || r.ID % 1000 != jj) continue; int V = (r.ID % 100000000) / 1000; if (V < vmin || V > vmax) continue;
                var t = string.Join(",", Skill.Tags(r, atkD, bulD).OrderBy(x => x));
                if (!groups.TryGetValue(t, out var l)) groups[t] = l = new(); l.Add(V);
            }
            Console.WriteLine($"J{J}:"); foreach (var g in groups) Console.WriteLine($"   [{g.Key}] x{g.Value.Count}: {string.Join(" ", g.Value.Take(30))}");
        }
    }
}
