using SoulsFormats;
static class Types
{
    // evtypes <taeDir> : event types in skill banks (a600-a999) whose int@8 looks like a skill judge (3000-6999), with counts
    public static void Run(string[] a)
    {
        var cnt = new SortedDictionary<int, (int n, string ex)>();
        foreach (var f in Directory.GetFiles(a[1], "*.tae"))
        {
            var bank = int.Parse(Path.GetFileNameWithoutExtension(f).Split('_').Last().TrimStart('a')); if (bank < 600) continue;
            var t = TAE.Read(f);
            foreach (var an in t.Animations) foreach (var e in an.Events)
                {
                    var p = e.GetParameterBytes(false);
                    for (int off = 0; off + 4 <= Math.Min(p.Length, 16); off += 4)
                    {
                        int v = BitConverter.ToInt32(p, off); if (v < 3000 || v > 6999) continue;
                        int key = e.Type * 100 + off; (int n, string ex) c = cnt.TryGetValue(key, out var x) ? x : (0, $"a{bank} {an.ID} {v}"); cnt[key] = (c.n + 1, c.ex);
                    }
                }
        }
        foreach (var kv in cnt) Console.WriteLine($"type {kv.Key / 100} off {kv.Key % 100}: {kv.Value.n}  e.g. {kv.Value.ex}");
    }
}
