using SoulsFormats;
static class Find
{
    public static void Run(string[] a)
    {
        var want = a[2].Split(',').Select(int.Parse).ToHashSet();
        foreach (var f in Directory.GetFiles(a[1], "*.tae"))
        {
            TAE t; try { t = TAE.Read(f); } catch { continue; }
            foreach (var an in t.Animations)
                foreach (var e in an.Events.Where(e => e.Type == 1 || e.Type == 2)) { var p = e.GetParameterBytes(false); if (p.Length >= 12 && want.Contains(BitConverter.ToInt32(p, 8))) Console.WriteLine($"{Path.GetFileName(f)} anim {an.ID} t{e.Type} J{BitConverter.ToInt32(p, 8)} @{e.StartTime:0.###}"); }
        }
    }
    public static void Imports(string[] a)
    {
        foreach (var b in a[2].Split(','))
        {
            var f = Directory.GetFiles(a[1], "*_" + b + ".tae").First(); var t = TAE.Read(f);
            foreach (var an in t.Animations) { var h = an.MiniHeader; Console.WriteLine($"{b} anim {an.ID} events={an.Events.Count} {h.Type} hkx {h.ImportsHKX}:{h.ImportHKXSourceAnimID} from {h.ImportFromAnimID}"); }
        }
    }
}
