using System.Text;
using SoulsFormats;

static class GemText
{
    const int Base = 790000;
    // tag -> (ru, en), in display order (specific first, generic last)
    static readonly (int tag, string ru, string en)[] Order =
    {
        (134, "атака рыжегривых", "Redmane attack"),
        (130, "навык Огненного рыцаря", "Fire Knight skill"),
        (132, "навык династии", "dynastic skill"),
        (133, "молниеносный навык", "lightning skill"),
        (163, "навык с использованием гравитации", "gravity skill"),
        (28,  "молитва Горнила", "Aspects of the Crucible incantation"),
        (34,  "молитва Микеллы", "Miquella's incantation"),
        (151, "навык «Призрачная пика»", "skill \"Spectral Lance\""),
        (152, "навык «Снаряды блестящих камней»", "skill \"Glintstone Pebble\""),
        (153, "навык «Удар молнии»", "skill \"Lightning Slash\""),
        (154, "навык «Расплата»", "skill \"Square Off\""),
        (155, "навык «Священный клинок»", "skill \"Sacred Blade\""),
        (167, "навык «Призрачный удар»", "skill \"Phantom Slash\""),
        (174, "навык «Удар с разворота»", "skill \"Spinning Slash\""),
        (175, "навык «Пронзающий выпад»", "skill \"Impaling Thrust\""),
        (125, "навык «Морозящий топот зверя»", "skill \"Divine Beast Frost Stomp\""),
        (142, "техника Сухого Листа", "Dryleaf technique"),
        (123, "атака магмой", "magma attack"),
        (124, "штормовая атака", "storm attack"),
        (129, "танцевальная и парная атака", "dancing and dual-wield attack"),
        (106, "атака рёвом", "roar attack"),
        (127, "удар ногой и топот", "kicking and stomping"),
        (128, "атака щитом", "shield attack"),
        (141, "атака кулаками", "fist attack"),
        (149, "критический удар", "critical hit"),
        (109, "приём с применением флаконов", "art employing perfume"),
        (119, "атака метательными клинками", "weapon-throwing attack"),
        (105, "атака стрелами и болтами", "arrow and bolt attack"),
        (140, "атака из большого лука", "greatbow attack"),
        (164, "стрельба сидя", "shot while sitting"),
        (111, "заряженный навык", "charged skill"),
        (100, "мощная атака", "charge attack"),
        (102, "атака в прыжке", "jump attack"),
        (121, "атака после переката и отскока", "attack after rolling or backstepping"),
        (122, "атака в рывке", "dash attack"),
        (120, "атака двуручным оружием", "two-handed attack"),
        (104, "последняя атака серии", "final hit of chain attacks"),
    };
    // implied / plain weapon attacks: not listed (112 is shown only when it is the only tag)
    static readonly HashSet<int> Generic = new() { 112, 136, 143 };
    // bow skills: arrow rows differ per arrow type, so tags come from the per-arrow analysis
    static readonly Dictionary<int, int[]> Bow = new()
    {
        [400] = new[] { 105, 140 }, [401] = new[] { 105 }, [402] = new[] { 105 }, [404] = new[] { 105 },
        [405] = new[] { 105, 164 }, [406] = new[] { 105, 163 }, [4210] = new[] { 105, 140 },
    };

    public static string Cap(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpper(s[0]) + s.Substring(1);

    // gemtext <reg> <taeDir> <itemRu> <menuRu> <menuEn> [write <outRegs> <outMenuRu> <outMenuEn>]   (outs = comma lists)
    public static void Run(string[] a)
    {
        var reg = SFUtil.DecryptERRegulation(a[1]);
        var gemFile = reg.Files.First(f => Path.GetFileNameWithoutExtension(f.Name) == "EquipParamGem");
        var gem = P.Param(reg, "EquipParamGem"); var sap = P.Param(reg, "SwordArtsParam"); var bpc = P.Param(reg, "BehaviorParam_PC");
        var atkD = P.Param(reg, "AtkParam_Pc").Rows.GroupBy(r => r.ID).ToDictionary(g => g.Key, g => g.First());
        var bulD = P.Param(reg, "Bullet").Rows.GroupBy(r => r.ID).ToDictionary(g => g.Key, g => g.First());
        var saD = sap.Rows.GroupBy(r => r.ID).ToDictionary(g => g.Key, g => g.First());
        var item = P.Fmgs(a[3]);
        var idx = new Dictionary<(int, int), List<(int V, PARAM.Row r)>>();
        foreach (var r in bpc.Rows) { int p = r.ID / 100000000, v = (r.ID % 100000000) / 1000, j = r.ID % 1000; if (!idx.TryGetValue((p, j), out var l)) idx[(p, j)] = l = new(); l.Add((v, r)); }
        var taes = Directory.GetFiles(a[2], "*.tae").ToDictionary(f => Path.GetFileNameWithoutExtension(f).Split('_').Last(), f => f);
        var known = Order.Select(o => o.tag).ToHashSet();

        var plan = new List<(int gemId, int textId, string ru, string en)>();
        var sb = new StringBuilder();
        foreach (var g in gem.Rows.Where(r => r.ID >= 10000))
        {
            int sa = Convert.ToInt32(P.V(g, "swordArtsParamId")); string gname = P.T(item, "GemName", g.ID);
            if (sa < 0 || !saD.TryGetValue(sa, out var srow) || string.IsNullOrEmpty(gname) || gname.Contains("[ERROR]")) { sb.AppendLine($"{g.ID}\t{gname}\tSA={sa}\tSKIP (no skill)"); continue; }
            var tags = new HashSet<int>();
            if (Bow.TryGetValue(sa, out var bt)) foreach (var t in bt) tags.Add(t);
            int n = Convert.ToInt32(P.V(srow, "swordArtsTypeNew")); string bank = "a" + (600 + n);
            if (taes.TryGetValue(bank, out var tf))
            {
                var tae = TAE.Read(tf); var judges = new SortedSet<int>();
                foreach (var an in tae.Animations)
                    foreach (var e in an.Events.Where(e => e.Type == 1 || e.Type == 2 || e.Type == 307 || e.Type == 304))
                    {
                        var pb = e.GetParameterBytes(false); int off = e.Type == 304 ? 4 : 8; if (pb.Length < off + 4) continue;
                        if (e.Type == 1 && BitConverter.ToInt32(pb, 0) == 64) continue;   // parry hitbox
                        if (e.Type == 307 && BitConverter.ToInt32(pb, 4) == 4) continue;  // backstab/riposte catch window (J500-561), not a hit of the skill
                        judges.Add(BitConverter.ToInt32(pb, off));
                    }
                foreach (var J in judges)
                {
                    int p = J < 1000 ? 1 : J / 1000, jj = J % 1000;
                    if (!idx.TryGetValue((p, jj), out var rows)) continue;
                    if (J < 1000 && Bow.ContainsKey(sa)) continue;                     // arrows handled above
                    var v0 = rows.Where(x => x.V == 0).ToList();
                    IEnumerable<PARAM.Row> use = v0.Count > 0 ? v0.Select(x => x.r)
                        : (J >= 1000 ? rows.Where(x => x.V % 100 == 0).Select(x => x.r) : Enumerable.Empty<PARAM.Row>());
                    foreach (var r in use) foreach (var t in Skill.Tags(r, atkD, bulD)) tags.Add(t);
                }
            }
            // Carian Retaliation: its glintblades come from BehaviorParam_PC 2140/2141 (not a TAE judge of bank a695)
            if (sa == 305) foreach (var r in bpc.Rows.Where(r => r.ID == 2140 || r.ID == 2141)) foreach (var t in Skill.Tags(r, atkD, bulD)) tags.Add(t);
            // Raptor of the Mists: after the warp (anim 40010) HKS SwordArtsStandDodge -> ExecFallAttack -> W_JumpAttack_Start_Falling,
            // i.e. the weapon's own jump attack (judges 150/160), which carries 102 on every weapon class
            if (sa == 802) tags.Add(102);
            var shown = tags.Where(t => !Generic.Contains(t)).ToList();
            var unknown = shown.Where(t => !known.Contains(t)).ToList();
            var ordered = Order.Where(o => shown.Contains(o.tag)).ToList();
            string ru, en;
            string tagStr = string.Join(",", tags.OrderBy(x => x));
            if (ordered.Count > 0) { ru = Cap(string.Join(", ", ordered.Select(o => o.ru))); en = Cap(string.Join(", ", ordered.Select(o => o.en))); }
            else if (tags.Contains(112)) { ru = "Атака навыком"; en = "Skill attack"; }
            else { sb.AppendLine($"{g.ID}\t{gname}\tSA={sa}\ttags[{tagStr}]\tNO ATTACK -> keep {P.V(g, "mountWepTextId")}"); continue; }
            int tid = Base + g.ID / 100;
            plan.Add((g.ID, tid, ru, en));
            sb.AppendLine($"{g.ID}\t{gname}\tSA={sa}\ttags[{tagStr}]{(unknown.Count > 0 ? " UNKNOWN " + string.Join(",", unknown) : "")}\t{tid}\t{ru}\t|| {en}");
        }
        Console.Write(sb.ToString());
        Console.WriteLine($"-- {plan.Count} gems get text");
        if (a.Length < 7 || a[6] != "write") return;

        // ---- FMG (GR_MenuText) ----
        void PatchMenu(string src, string[] outs, bool ru)
        {
            var orig = File.ReadAllBytes(src);
            var bnd = BND4.Read(orig);
            if (!bnd.Write().AsSpan().SequenceEqual(orig)) throw new Exception("msgbnd round-trip differs: " + src);
            foreach (var other in bnd.Files.Where(x => Path.GetFileNameWithoutExtension(x.Name).StartsWith("GR_MenuText_")))
            {
                var of = FMG.Read(other.Bytes);
                var clash = of.Entries.FirstOrDefault(e => e.ID >= Base && e.ID < Base + 10000);
                if (clash != null) throw new Exception($"id clash in {other.Name}: {clash.ID}");
            }
            var f = bnd.Files.First(x => Path.GetFileNameWithoutExtension(x.Name) == "GR_MenuText");
            var fmg = FMG.Read(f.Bytes);
            if (!fmg.Write().AsSpan().SequenceEqual(f.Bytes.Span)) throw new Exception("GR_MenuText round-trip differs: " + src);
            int removed = fmg.Entries.RemoveAll(e => e.ID >= Base && e.ID < Base + 10000);   // our own block from an earlier run
            Console.WriteLine($"menu {(ru ? "ru" : "en")}: removed {removed} old entries");
            foreach (var x in plan) fmg.Entries.Add(new FMG.Entry(fmg, x.textId, ru ? x.ru : x.en));
            fmg.Entries = fmg.Entries.OrderBy(e => e.ID).ToList();
            f.Bytes = fmg.Write();
            var bytes = bnd.Write();
            foreach (var o in outs) File.WriteAllBytes(o, bytes);
            Console.WriteLine($"menu {(ru ? "ru" : "en")}: +{plan.Count} entries -> {string.Join(" ; ", outs)}");
        }

        // ---- regulation (EquipParamGem.mountWepTextId only) ----
        var gem2 = P.Param(reg, "EquipParamGem");
        if (!gem2.Write().AsSpan().SequenceEqual(gemFile.Bytes.Span)) throw new Exception("EquipParamGem round-trip differs");
        var byId = gem2.Rows.GroupBy(r => r.ID).ToDictionary(g => g.Key, g => g.First());

        PatchMenu(a[4], a[8].Split(','), true);
        PatchMenu(a[5], a[9].Split(','), false);
        foreach (var x in plan) byId[x.gemId].Cells.First(c => c.Def.InternalName == "mountWepTextId").Value = x.textId;
        var inPlan = plan.Select(x => x.gemId).ToHashSet();
        foreach (var r in gem2.Rows.Where(r => !inPlan.Contains(r.ID)))
        {
            var c = r.Cells.First(c => c.Def.InternalName == "mountWepTextId"); int v = Convert.ToInt32(c.Value);
            if (v >= Base && v < Base + 10000) { c.Value = 3020; Console.WriteLine($"gem {r.ID}: no attack any more, {v} -> 3020"); }
        }
        gemFile.Bytes = gem2.Write();
        foreach (var o in a[7].Split(',')) SFUtil.EncryptERRegulation(o, reg);
        Console.WriteLine($"regulation: {plan.Count} gems -> {a[7]}");
    }
}
