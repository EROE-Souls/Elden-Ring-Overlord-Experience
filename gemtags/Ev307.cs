using SoulsFormats;
static class Ev307
{
    public static void Run(string[] a)
    {
        var cnt = new SortedDictionary<string, List<string>>();
        foreach (var f in Directory.GetFiles(a[1], "*.tae"))
        {
            var bank = Path.GetFileNameWithoutExtension(f).Split('_').Last(); var t = TAE.Read(f);
            foreach (var an in t.Animations) foreach (var e in an.Events.Where(e => e.Type == 307 || e.Type == 304))
                {
                    var p = e.GetParameterBytes(false); string k = $"t{e.Type} " + string.Join(" ", Enumerable.Range(0, Math.Min(4, p.Length / 4)).Select(i => BitConverter.ToInt32(p, i * 4)));
                    if (!cnt.TryGetValue(k, out var l)) cnt[k] = l = new(); if (l.Count < 6) l.Add($"{bank}/{an.ID}"); else if (l.Count == 6) l.Add("…");
                }
        }
        foreach (var kv in cnt) Console.WriteLine($"{kv.Key}\t{string.Join(" ", kv.Value)}");
    }
}
