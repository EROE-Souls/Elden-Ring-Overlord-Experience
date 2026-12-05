using System.Text;
using System.Text.RegularExpressions;
using SoulsFormats;

static class P
{
    const string Defs = @"D:\Build\Smithbox\Assets\PARAM\ER\Defs";
    static Dictionary<string, PARAMDEF> defs;
    static Dictionary<string, PARAMDEF> LoadDefs()
    {
        if (defs != null) return defs;
        defs = new(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.GetFiles(Defs, "*.xml")) { var d = PARAMDEF.XmlDeserialize(f); defs[d.ParamType] = d; }
        return defs;
    }
    public static PARAM Param(BND4 reg, string name)
    {
        var file = reg.Files.First(f => Path.GetFileNameWithoutExtension(f.Name).Equals(name, StringComparison.OrdinalIgnoreCase));
        var p = PARAM.Read(file.Bytes); p.ApplyParamdef(LoadDefs()[p.ParamType]); return p;
    }
    public static Dictionary<string, FMG> Fmgs(string bnd)
    {
        var r = new Dictionary<string, FMG>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in BND4.Read(bnd).Files.Where(f => f.Name.EndsWith(".fmg"))) r[Path.GetFileNameWithoutExtension(f.Name)] = FMG.Read(f.Bytes);
        return r;
    }
    public static string T(Dictionary<string, FMG> m, string baseName, int id)
    {
        foreach (var n in new[] { baseName + "_dlc02", baseName + "_dlc01", baseName })
            if (m.TryGetValue(n, out var f)) { var e = f.Entries.FirstOrDefault(x => x.ID == id); if (e != null && e.Text != null) return e.Text; }
        return null;
    }
    public static object V(PARAM.Row r, string f) => r.Cells.First(c => c.Def.InternalName == f).Value;

    static int Main(string[] a)
    {
        Console.OutputEncoding = Encoding.UTF8;
        switch (a[0])
        {
            case "fmg": // fmg <msgbnd> <fmgName> <from> [to]
                {
                    var m = Fmgs(a[1]); var f = m[a[2]]; int from = int.Parse(a[3]), to = a.Length > 4 ? int.Parse(a[4]) : from;
                    foreach (var e in f.Entries.Where(e => e.ID >= from && e.ID <= to)) Console.WriteLine($"{e.ID}\t{(e.Text ?? "<null>").Replace("\n", "\n")}");
                    break;
                }
            case "fmgfind": // fmgfind <msgbnd> <regex> [fmgNameRegex]
                {
                    var rx = new Regex(a[2], RegexOptions.IgnoreCase); var nrx = a.Length > 3 ? new Regex(a[3], RegexOptions.IgnoreCase) : null;
                    foreach (var kv in Fmgs(a[1])) { if (nrx != null && !nrx.IsMatch(kv.Key)) continue; foreach (var e in kv.Value.Entries.Where(e => e.Text != null && rx.IsMatch(e.Text))) Console.WriteLine($"{kv.Key}\t{e.ID}\t{e.Text.Replace("\n", "\n")}"); }
                    break;
                }
            case "gems": // gems <reg> <itembnd> <menubnd>
                {
                    var reg = SFUtil.DecryptERRegulation(a[1]); var gem = Param(reg, "EquipParamGem"); var item = Fmgs(a[2]); var menu = Fmgs(a[3]);
                    foreach (var r in gem.Rows)
                    {
                        int sa = Convert.ToInt32(V(r, "swordArtsParamId")); int mt = Convert.ToInt32(V(r, "mountWepTextId"));
                        Console.WriteLine($"{r.ID}\t{T(item, "GemName", r.ID)}\tSA={sa}\t{(sa >= 0 ? T(item, "ArtsName", sa) : "")}\tmt={mt}\t{(mt >= 0 ? T(menu, "GR_MenuText", mt) : "")}");
                    }
                    break;
                }
            case "skilltags": Skill.Run(a); break;
            case "tagrefs": Refs.Run(a); break;
            case "tagitems": Refs2.Run(a); break;
            case "judge": Judge.Run(a); break;
            case "gemtext": GemText.Run(a); break;
            case "ev307": Ev307.Run(a); break;
            case "jfind": Find.Run(a); break;
            case "evtypes": Types.Run(a); break;
            case "imports": Find.Imports(a); break;
            default: Console.WriteLine("unknown"); return 1;
        }
        return 0;
    }
}
