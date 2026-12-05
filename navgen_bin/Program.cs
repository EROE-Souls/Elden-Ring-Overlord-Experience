using System.Numerics;
using System.Reflection;
using HKLib.hk2018;
using HKLib.Serialization.hk2018;
using HKLib.Reflection.hk2018;

var reg = HavokTypeRegistry.Load(@"D:\Build\Smithbox\Res\HavokTypeRegistry20180100.xml");
var ser = new HKLib.Serialization.hk2018.Binary.HavokBinarySerializer(reg);
if (args[0] == "winding")
{
    // winding <tris.bin...> : near-horizontal triangles with normal up vs down, per asset id group
    foreach (var p in args.Skip(1))
    {
        var t = Geo.LoadTris(p); var g = t.Where(x => MathF.Abs(x.N.Y) > 0.9f).GroupBy(x => x.A >= 100 ? "terrain" : "asset");
        foreach (var gg in g) Console.WriteLine($"{Path.GetFileName(p)} {gg.Key}: up {gg.Count(x => x.N.Y > 0)}, down {gg.Count(x => x.N.Y < 0)}");
    }
    return;
}
if (args[0] == "yhist")
{
    // yhist <tris.bin> x0 z0 x1 z1 : height histogram (2 m buckets) of triangle centroids in the box, per asset id
    var inv = System.Globalization.CultureInfo.InvariantCulture; float x0 = float.Parse(args[2], inv), z0 = float.Parse(args[3], inv), x1 = float.Parse(args[4], inv), z1 = float.Parse(args[5], inv);
    var t = Geo.LoadTris(args[1]).Select(q => (q.A, c: (q.P0 + q.P1 + q.P2) / 3, q.N)).Where(q => q.c.X >= x0 && q.c.X <= x1 && q.c.Z >= z0 && q.c.Z <= z1).ToList();
    foreach (var g in t.GroupBy(q => (int)MathF.Floor(q.c.Y / 2) * 2).OrderBy(g => g.Key)) Console.WriteLine($"y {g.Key,4}: {g.Count(),5} tris (up {g.Count(q => q.N.Y > 0.64f)}) assets {string.Join(",", g.Select(q => q.A).Distinct().Take(8))}");
    return;
}
if (args[0] == "boxdump")
{
    // boxdump <geomhkxbnd.dcx> : fields of box/polytope shapes and their body transforms
    var bnd = SoulsFormats.BND4.Read(args[1]);
    foreach (var f in bnd.Files.Where(f => f.Name.Contains(".hkx")))
    {
        var bytes = f.Name.EndsWith(".dcx") ? SoulsFormats.DCX.Decompress(f.Bytes).ToArray() : f.Bytes.ToArray();
        var s2 = new HKLib.Serialization.hk2018.Binary.HavokBinarySerializer(reg); List<IHavokObject> cobjs; using (var ms = new MemoryStream(bytes)) cobjs = s2.ReadAllObjects(ms).ToList();
        foreach (var body in cobjs.OfType<hknpBodyCinfo>().Take(3))
        {
            var sh = body.m_shape; Console.WriteLine($"body pos={body.m_position} rot={body.m_orientation} shape={sh?.GetType().Name}");
            if (sh == null) continue;
            foreach (var fi in sh.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance)) { var v = fi.GetValue(sh); string txt = v is System.Collections.IList l ? $"list[{l.Count}] " + string.Join(" ", l.Cast<object>().Take(10)) : v?.ToString(); Console.WriteLine($"   {fi.Name} = {txt}"); }
        }
    }
    return;
}
if (args[0] == "assetstats")
{
    // assetstats <tris.bin> <list.txt> <idOffset> : per asset id: model, tri count, bbox size, up-facing (ny>0.6) area share
    var tl = Geo.LoadTris(args[1]); var names = File.ReadAllLines(args[2]); int off = int.Parse(args[3]);
    foreach (var g in tl.GroupBy(t => t.A).OrderBy(g => g.Key))
    {
        var pts = g.SelectMany(t => new[] { t.P0, t.P1, t.P2 }).ToList(); var mn = new Vector3(pts.Min(p => p.X), pts.Min(p => p.Y), pts.Min(p => p.Z)); var mx = new Vector3(pts.Max(p => p.X), pts.Max(p => p.Y), pts.Max(p => p.Z));
        float up = 0, all = 0; foreach (var t in g) { float ar = Vector3.Cross(t.P1 - t.P0, t.P2 - t.P0).Length() / 2; all += ar; if (t.N.Y > 0.6f) up += ar; }
        int li = g.Key - off; var asName = li >= 0 && li < names.Length ? names[li].Split('\t')[0] : "?";
        Console.WriteLine($"{g.Key}\t{asName}\ttris {g.Count()}\tsize {mx.X - mn.X:0.0}x{mx.Y - mn.Y:0.0}x{mx.Z - mn.Z:0.0}\tmin {mn.X:0.0},{mn.Y:0.0},{mn.Z:0.0}\tup {up:0}/{all:0} m2");
    }
    return;
}
if (args[0] == "assetcol")
{
    // assetcol <area_assets.txt> <aegDir> <out.bin> : collision triangles of every listed asset placed by its MSB transform (h, else l collision)
    var inv = System.Globalization.CultureInfo.InvariantCulture; var shapesSeen = new Dictionary<string, int>();
    using var bw = new BinaryWriter(File.Create(args[3])); int ai = -1, total = 0;
    var cache = new Dictionary<string, List<(Vector3, Vector3, Vector3)>>();
    foreach (var line in File.ReadAllLines(args[1]))
    {
        ai++; var c = line.Split('\t'); string name = c[0], mdl = c[1].ToLower(); var P = c[2].Split(',').Select(v => float.Parse(v, inv)).ToArray(); var R = c[3].Split(',').Select(v => float.Parse(v, inv)).ToArray(); var S = c[4].Split(',').Select(v => float.Parse(v, inv)).ToArray();
        if (!cache.TryGetValue(mdl, out var local))
        {
            local = new(); cache[mdl] = local;
            string dir = Path.Combine(args[2], mdl.Substring(0, 6)); string path = Path.Combine(dir, mdl + "_h.geomhkxbnd.dcx"); if (!File.Exists(path)) path = Path.Combine(dir, mdl + "_l.geomhkxbnd.dcx");
            if (File.Exists(path))
            {
                var bnd = SoulsFormats.BND4.Read(path);
                foreach (var f in bnd.Files.Where(f => f.Name.Contains(".hkx")))
                {
                    var bytes = f.Name.EndsWith(".dcx") ? SoulsFormats.DCX.Decompress(f.Bytes).ToArray() : f.Bytes.ToArray();
                    var s2 = new HKLib.Serialization.hk2018.Binary.HavokBinarySerializer(reg); List<IHavokObject> cobjs;
                    try { using var ms = new MemoryStream(bytes); cobjs = s2.ReadAllObjects(ms).ToList(); } catch (Exception e) { Console.WriteLine($"{mdl}: {f.Name} unreadable {e.GetType().Name}"); continue; }
                    foreach (var body in cobjs.OfType<hknpBodyCinfo>())
                    {
                        string sk = body.m_shape?.GetType().Name ?? "null"; shapesSeen[sk] = shapesSeen.GetValueOrDefault(sk) + 1;
                        Vector3 Xf(Vector3 v) => Vector3.Transform(v, body.m_orientation) + new Vector3(body.m_position.X, body.m_position.Y, body.m_position.Z);
                        if (body.m_shape is hknpConvexPolytopeShape poly) { foreach (var (p0, p1, p2) in Geo.Polytope(poly.m_planes)) local.Add((Xf(p0), Xf(p1), Xf(p2))); continue; }
                        if (body.m_shape is not hknpCompressedMeshShape cms2) continue; var cd = (hknpCompressedMeshShapeData)cms2.m_data; var mt = cd.m_meshTree;
                        Vector3 Shared(ulong v) { var a = mt.m_domain.m_min; var b = mt.m_domain.m_max; return new Vector3((float)((v & 0x1FFFFF) * ((double)(b.X - a.X) / 2097151.0) + a.X), (float)(((v >> 21) & 0x1FFFFF) * ((double)(b.Y - a.Y) / 2097151.0) + a.Y), (float)(((v >> 42) & 0x3FFFFF) * ((double)(b.Z - a.Z) / 4194303.0) + a.Z)); }
                        foreach (var sec in mt.m_sections)
                        {
                            var off = new Vector3(sec.m_codecParms[0], sec.m_codecParms[1], sec.m_codecParms[2]); var sc = new Vector3(sec.m_codecParms[3], sec.m_codecParms[4], sec.m_codecParms[5]);
                            Vector3 V(int i) => i < sec.m_numPackedVertices ? Xf(new Vector3((mt.m_packedVertices[i + (int)sec.m_firstPackedVertexIndex] & 0x7FF) * sc.X + off.X, ((mt.m_packedVertices[i + (int)sec.m_firstPackedVertexIndex] >> 11) & 0x7FF) * sc.Y + off.Y, ((mt.m_packedVertices[i + (int)sec.m_firstPackedVertexIndex] >> 22) & 0x3FF) * sc.Z + off.Z)) : Xf(Shared(mt.m_sharedVertices[mt.m_sharedVerticesIndex[(int)(i + sec.m_firstSharedVertexIndex - sec.m_numPackedVertices)]]));
                            for (int j = 0; j < sec.m_numPrimitives; j++)
                            {
                                var pr = mt.m_primitives[j + (int)sec.m_firstPrimitiveIndex]; var ix = pr.m_indices; if (ix[0] == 222 && ix[1] == 173 && ix[2] == 222 && ix[3] == 173) continue;
                                local.Add((V(ix[0]), V(ix[1]), V(ix[2]))); if (ix[2] != ix[3]) local.Add((V(ix[0]), V(ix[2]), V(ix[3])));
                            }
                        }
                    }
                }
            }
        }
        if (local.Count == 0) continue;
        float d2r = MathF.PI / 180; float sg = float.Parse(Environment.GetEnvironmentVariable("ROTSIGN") ?? "1", inv); var M = Matrix4x4.CreateScale(S[0], S[1], S[2]) * Matrix4x4.CreateRotationX(sg * R[0] * d2r) * Matrix4x4.CreateRotationZ(sg * R[2] * d2r) * Matrix4x4.CreateRotationY(sg * R[1] * d2r) * Matrix4x4.CreateTranslation(P[0], P[1], P[2]);
        foreach (var (a, b, cc) in local) { bw.Write(ai); foreach (var p in new[] { a, b, cc }) { var w = Vector3.Transform(p, M); bw.Write(w.X); bw.Write(w.Y); bw.Write(w.Z); } }
        total += local.Count;
    }
    Console.WriteLine($"assets {ai + 1}, triangles {total}; shapes: {string.Join(", ", shapesSeen.Select(k => k.Key + "=" + k.Value))}");
    return;
}
if (args[0] == "col")
{
    // col <bhd> <bdt> <out.bin> x0 z0 x1 z1 : terrain collision triangles (hknpCompressedMeshShape) inside the xz box
    var inv = System.Globalization.CultureInfo.InvariantCulture; float bx0 = float.Parse(args[4], inv), bz0 = float.Parse(args[5], inv), bx1 = float.Parse(args[6], inv), bz1 = float.Parse(args[7], inv);
    var bxf = SoulsFormats.BXF4.Read(args[1], args[2]);
    var comp = bxf.Files.First(f => f.Name.Contains(".compendium")); var compBytes = SoulsFormats.DCX.Decompress(comp.Bytes).ToArray();
    using var bw = new BinaryWriter(File.Create(args[3])); int fileIdx = 0, total = 0;
    foreach (var f in bxf.Files.Where(f => f.Name.EndsWith(".hkx.dcx")))
    {
        var colSkip = Environment.GetEnvironmentVariable("COL_SKIP"); if (!string.IsNullOrEmpty(colSkip) && System.Text.RegularExpressions.Regex.IsMatch(f.Name, colSkip)) { Console.WriteLine($"skip {f.Name}"); fileIdx++; continue; }
        var s2 = new HKLib.Serialization.hk2018.Binary.HavokBinarySerializer(reg); using (var cms = new MemoryStream(compBytes)) s2.LoadCompendium(cms);
        List<IHavokObject> cobjs; using (var ms = new MemoryStream(SoulsFormats.DCX.Decompress(f.Bytes).ToArray())) cobjs = s2.ReadAllObjects(ms).ToList();
        var bodies = cobjs.OfType<hknpBodyCinfo>().ToList(); int n = 0; var mn = new Vector3(float.MaxValue); var mx = new Vector3(float.MinValue);
        foreach (var body in bodies)
        {
            if (body.m_shape is not hknpCompressedMeshShape cms2) continue; var cd = (hknpCompressedMeshShapeData)cms2.m_data; var mt = cd.m_meshTree;
            Vector3 Shared(ulong v) { var a = mt.m_domain.m_min; var b = mt.m_domain.m_max; return new Vector3((float)((v & 0x1FFFFF) * ((double)(b.X - a.X) / 2097151.0) + a.X), (float)(((v >> 21) & 0x1FFFFF) * ((double)(b.Y - a.Y) / 2097151.0) + a.Y), (float)(((v >> 42) & 0x3FFFFF) * ((double)(b.Z - a.Z) / 4194303.0) + a.Z)); }
            Vector3 Xf(Vector3 v) => Vector3.Transform(v, body.m_orientation) + new Vector3(body.m_position.X, body.m_position.Y, body.m_position.Z);
            foreach (var sec in mt.m_sections)
            {
                var off = new Vector3(sec.m_codecParms[0], sec.m_codecParms[1], sec.m_codecParms[2]); var sc = new Vector3(sec.m_codecParms[3], sec.m_codecParms[4], sec.m_codecParms[5]);
                Vector3 V(int i) => i < sec.m_numPackedVertices ? Xf(new Vector3((mt.m_packedVertices[i + (int)sec.m_firstPackedVertexIndex] & 0x7FF) * sc.X + off.X, ((mt.m_packedVertices[i + (int)sec.m_firstPackedVertexIndex] >> 11) & 0x7FF) * sc.Y + off.Y, ((mt.m_packedVertices[i + (int)sec.m_firstPackedVertexIndex] >> 22) & 0x3FF) * sc.Z + off.Z)) : Xf(Shared(mt.m_sharedVertices[mt.m_sharedVerticesIndex[(int)(i + sec.m_firstSharedVertexIndex - sec.m_numPackedVertices)]]));
                for (int j = 0; j < sec.m_numPrimitives; j++)
                {
                    var pr = mt.m_primitives[j + (int)sec.m_firstPrimitiveIndex]; var ix = pr.m_indices; if (ix[0] == 222 && ix[1] == 173 && ix[2] == 222 && ix[3] == 173) continue;
                    var tl = new List<(Vector3, Vector3, Vector3)> { (V(ix[0]), V(ix[1]), V(ix[2])) }; if (ix[2] != ix[3]) tl.Add((V(ix[0]), V(ix[2]), V(ix[3])));
                    foreach (var (p0, p1, p2) in tl)
                    {
                        mn = Vector3.Min(mn, Vector3.Min(p0, Vector3.Min(p1, p2))); mx = Vector3.Max(mx, Vector3.Max(p0, Vector3.Max(p1, p2)));
                        if (MathF.Max(p0.X, MathF.Max(p1.X, p2.X)) < bx0 || MathF.Min(p0.X, MathF.Min(p1.X, p2.X)) > bx1 || MathF.Max(p0.Z, MathF.Max(p1.Z, p2.Z)) < bz0 || MathF.Min(p0.Z, MathF.Min(p1.Z, p2.Z)) > bz1) continue;
                        bw.Write(1000 + fileIdx); foreach (var p in new[] { p0, p1, p2 }) { bw.Write(p.X); bw.Write(p.Y); bw.Write(p.Z); } n++;
                    }
                }
            }
        }
        foreach (var b in bodies) { var sh = b.m_shape; string info = sh?.GetType().Name ?? "null"; if (sh is hknpCompressedMeshShape q) { var mt2 = ((hknpCompressedMeshShapeData)q.m_data).m_meshTree; info += $" sections={mt2.m_sections.Count} prims={mt2.m_primitives.Count} packed={mt2.m_packedVertices.Count} shared={mt2.m_sharedVertices.Count} pos={b.m_position}"; } Console.WriteLine("   body: " + info); }
        Console.WriteLine($"{f.Name}: bodies {bodies.Count}, tris in box {n}, bounds {mn} .. {mx}"); total += n; fileIdx++;
    }
    Console.WriteLine($"total {total}");
    return;
}
List<IHavokObject> objs; using (var fs = File.OpenRead(args[1])) objs = ser.ReadAllObjects(fs).ToList();
var nm = objs.OfType<hkaiNavMesh>().Single();

if (args[0] == "regen") { Regen.Run(objs, nm, args, ser); return; }
if (args[0] == "sym")
{
    var F = nm.m_faces; var E = nm.m_edges; var faceOf = new int[E.Count]; Array.Fill(faceOf, -1); int sumEdges = 0;
    for (int f = 0; f < F.Count; f++) { sumEdges += F[f].m_numEdges; for (int e = 0; e < F[f].m_numEdges; e++) faceOf[F[f].m_startEdgeIndex + e] = f; }
    int bad = 0, unref = 0, pointToUnref = 0; var flagsUnref = new Dictionary<string, int>();
    for (int k = 0; k < E.Count; k++)
    {
        if (faceOf[k] < 0) { unref++; var fl = E[k].m_flags.ToString(); flagsUnref[fl] = flagsUnref.GetValueOrDefault(fl) + 1; continue; }
        var ed = E[k]; if (ed.m_oppositeFace == 0xFFFFFFFF) continue; if (faceOf[ed.m_oppositeEdge] < 0) { pointToUnref++; continue; }
        var o = E[(int)ed.m_oppositeEdge]; if (o.m_oppositeEdge != k || faceOf[ed.m_oppositeEdge] != ed.m_oppositeFace || o.m_a != ed.m_b || o.m_b != ed.m_a) { bad++; if (bad <= 5) Console.WriteLine($"  e{k} f{faceOf[k]} ({ed.m_a}->{ed.m_b}) opp e{ed.m_oppositeEdge} f{ed.m_oppositeFace}: other ({o.m_a}->{o.m_b}) opp e{o.m_oppositeEdge} f{o.m_oppositeFace}, flags {ed.m_flags}/{o.m_flags}"); }
    }
    Console.WriteLine($"edges {E.Count}, referenced by faces {sumEdges}, unreferenced {unref} ({string.Join(",", flagsUnref.Select(k => k.Key + "=" + k.Value))}), links to unreferenced {pointToUnref}, asymmetric {bad}");
    return;
}
if (args[0] == "comp")
{
    // comp <nav.hkx> x y z : connected component (regular + user edges) of the face under the point: size, bbox, height range
    var inv = System.Globalization.CultureInfo.InvariantCulture; float px = float.Parse(args[2], inv), py = float.Parse(args[3], inv), pz = float.Parse(args[4], inv);
    var F = nm.m_faces; var E = nm.m_edges; var V = nm.m_vertices; int start = -1;
    for (int f = 0; f < F.Count && start < 0; f++) { var p = Enumerable.Range(0, F[f].m_numEdges).Select(e => V[E[F[f].m_startEdgeIndex + e].m_a]).ToList(); bool inside = false; for (int i = 0, j = p.Count - 1; i < p.Count; j = i++) if ((p[i].Z > pz) != (p[j].Z > pz) && px < (p[j].X - p[i].X) * (pz - p[i].Z) / (p[j].Z - p[i].Z) + p[i].X) inside = !inside; if (inside && MathF.Abs(p.Average(q => q.Y) - py) < 1.5f) start = f; }
    if (start < 0) { Console.WriteLine("no face under point"); return; }
    var seen = new HashSet<int> { start }; var q = new Queue<int>(); q.Enqueue(start);
    while (q.Count > 0) { int f = q.Dequeue(); var fc = F[f]; var idx = Enumerable.Range(fc.m_startEdgeIndex, fc.m_numEdges).ToList(); if (fc.m_numUserEdges > 0) idx.AddRange(Enumerable.Range(fc.m_startUserEdgeIndex, fc.m_numUserEdges)); foreach (var e in idx) { var of = E[e].m_oppositeFace; if (of != 0xFFFFFFFF && of < F.Count && seen.Add((int)of)) q.Enqueue((int)of); } }
    var verts = seen.SelectMany(f => Enumerable.Range(0, F[f].m_numEdges).Select(e => V[E[F[f].m_startEdgeIndex + e].m_a])).ToList();
    Console.WriteLine($"face {start}: component {seen.Count} faces, x {verts.Min(v => v.X):0.#}..{verts.Max(v => v.X):0.#}, y {verts.Min(v => v.Y):0.#}..{verts.Max(v => v.Y):0.#}, z {verts.Min(v => v.Z):0.#}..{verts.Max(v => v.Z):0.#}");
    return;
}
if (args[0] == "facedata")
{
    var F = nm.m_faces; var E = nm.m_edges; var V = nm.m_vertices;
    foreach (var g in Enumerable.Range(0, F.Count).GroupBy(f => nm.m_faceData[f]).OrderBy(g => g.Key))
    {
        var cs = g.Select(f => { var p = Enumerable.Range(0, F[f].m_numEdges).Select(e => V[E[F[f].m_startEdgeIndex + e].m_a]).ToList(); return new Vector3(p.Average(q => q.X), p.Average(q => q.Y), p.Average(q => q.Z)); }).ToList();
        Console.WriteLine($"faceData {g.Key} (0x{g.Key:X}): {g.Count()} faces; y {cs.Min(c => c.Y):0.#}..{cs.Max(c => c.Y):0.#}; sample {string.Join(" ", cs.Take(4).Select(c => $"({c.X:0},{c.Y:0},{c.Z:0})"))}");
    }
    var inv = System.Globalization.CultureInfo.InvariantCulture;
    if (args.Length > 5) { float x0 = float.Parse(args[2], inv), z0 = float.Parse(args[3], inv), x1 = float.Parse(args[4], inv), z1 = float.Parse(args[5], inv);
        var sel = Enumerable.Range(0, F.Count).Where(f => { var p = V[E[F[f].m_startEdgeIndex].m_a]; return p.X >= x0 && p.X <= x1 && p.Z >= z0 && p.Z <= z1 && p.Y > 18 && p.Y < 45; }).ToList();
        Console.WriteLine("in box: " + string.Join(", ", sel.GroupBy(f => nm.m_faceData[f]).Select(g => $"{g.Key}:{g.Count()}"))); }
    return;
}
if (args[0] == "clrexact")
{
    // test exact per-face pair-count formulas against the stored offsets
    var cache = objs.OfType<hkaiNavMeshClearanceCache>().First(); var F = nm.m_faces; var E = nm.m_edges;
    var blockedFlag = (hkaiNavMesh.EdgeFlagBits)Enum.Parse(typeof(hkaiNavMesh.EdgeFlagBits), "EDGE_BLOCKED");
    var names = new[] { "trav+allUser", "trav+userWithOpp", "trav+userNotBlocked", "numEdges+numUser", "trav only", "allEdges" };
    var ok = new int[names.Length]; var total = new long[names.Length]; var miss = new List<string>[names.Length]; for (int i = 0; i < miss.Length; i++) miss[i] = new();
    for (int f = 0; f < F.Count; f++)
    {
        var fc = F[f]; uint next = f + 1 < F.Count ? cache.m_faceOffsets[f + 1] : (uint)cache.m_edgePairClearances.Count; int cnt = (int)(next - cache.m_faceOffsets[f]);
        int trav = 0; for (int e = 0; e < fc.m_numEdges; e++) if (E[fc.m_startEdgeIndex + e].m_oppositeFace != 0xFFFFFFFF) trav++;
        int uAll = fc.m_numUserEdges, uOpp = 0, uNb = 0; for (int u = 0; u < fc.m_numUserEdges; u++) { var ue = E[fc.m_startUserEdgeIndex + u]; if (ue.m_oppositeFace != 0xFFFFFFFF) uOpp++; if (!ue.m_flags.HasFlag(blockedFlag)) uNb++; }
        var ks = new[] { trav + uAll, trav + uOpp, trav + uNb, fc.m_numEdges + uAll, trav, (int)fc.m_numEdges };
        for (int i = 0; i < ks.Length; i++) { int k = ks[i]; int exp = 1 + k * (k - 1) / 2; total[i] += exp; if (exp == cnt) ok[i]++; else if (miss[i].Count < 4) miss[i].Add($"f{f}: edges {fc.m_numEdges} trav {trav} user {uAll}/{uOpp}/{uNb} -> stored {cnt}, formula {exp}"); }
    }
    for (int i = 0; i < names.Length; i++) Console.WriteLine($"{names[i]}: exact for {ok[i]} of {F.Count}; total {total[i]} vs stored {cache.m_edgePairClearances.Count}; e.g. {string.Join(" | ", miss[i])}");
    Console.WriteLine($"offsets monotonic: {Enumerable.Range(1, F.Count - 1).All(f => cache.m_faceOffsets[f] >= cache.m_faceOffsets[f - 1])}; first {cache.m_faceOffsets[0]}; unusedEdgePairElements {cache.m_unusedEdgePairElements}");
    return;
}
if (args[0] == "clrterm")
{
    var F = nm.m_faces; int ci = 0;
    foreach (var cache in objs.OfType<hkaiNavMeshClearanceCache>())
    {
        int okTerm = 0, inner255 = 0, minusOne = 0; var P = cache.m_edgePairClearances;
        for (int f = 0; f < F.Count; f++)
        {
            if (cache.m_faceOffsets[f] == 0xFFFFFFFF) { minusOne++; continue; }
            int st = (int)cache.m_faceOffsets[f], en = f + 1 < F.Count ? (int)cache.m_faceOffsets[f + 1] : P.Count;
            if (en > st && en <= P.Count && P[en - 1] == 255) okTerm++; for (int k = st; k < en - 1 && k < P.Count; k++) if (P[k] == 255) inner255++;
        }
        Console.WriteLine($"cache {ci++}: faces {F.Count}, blocks ending with 0xFF {okTerm}, 0xFF inside a block {inner255}, offsets -1: {minusOne}; pair values max below 255: {P.Where(x => x != 255).DefaultIfEmpty((byte)0).Max()}; mcp interpolant max {cache.m_mcpData.Max(m => m.m_interpolant)}, mcp clearance max {cache.m_mcpData.Max(m => m.m_clearance)} (255 count {cache.m_mcpData.Count(m => m.m_clearance == 255)}), vertex max {cache.m_vertexClearances.Max()} (255 count {cache.m_vertexClearances.Count(v => v == 255)})");
    }
    return;
}
if (args[0] == "types")
{
    void P(Type t) { Console.WriteLine($"{t.FullName}: " + string.Join(", ", t.GetFields(BindingFlags.Public | BindingFlags.Instance).Select(f => f.FieldType.FullName + " " + f.Name))); }
    P(nm.m_faces[0].GetType()); P(nm.m_edges[0].GetType()); P(nm.GetType()); P(typeof(hkaiNavMeshClearanceCache)); P(objs.OfType<hkaiNavMeshClearanceCache>().First().m_mcpData[0].GetType());
    var impl = objs.First(o => o.GetType().Name == "Impl"); P(impl.GetType()); var tree = impl.GetType().GetField("m_tree").GetValue(impl); P(tree.GetType());
    P(objs.First(o => o.GetType().Name == "Aabb6BytesCodec").GetType()); P(typeof(hkaiStaticTreeNavMeshQueryMediator)); P(typeof(hkcdStaticAabbTree));
    Console.WriteLine("flags enum values: " + string.Join(",", Enum.GetNames(nm.m_edges[0].m_flags.GetType())));
    return;
}
if (args[0] == "codec")
{
    var node0 = objs.First(o => o.GetType().Name == "Aabb6BytesCodec");
    var t = node0.GetType();
    Console.WriteLine(string.Join(", ", t.GetFields(BindingFlags.Public | BindingFlags.Instance | BindingFlags.NonPublic).Select(f => f.FieldType.Name + " " + f.Name)));
    var impl = objs.First(o => o.GetType().Name == "Impl"); var tree = impl.GetType().GetField("m_tree").GetValue(impl);
    var nodes = (System.Collections.IList)tree.GetType().GetField("m_nodes").GetValue(tree);
    for (int i = 0; i < 24; i++) { var n = nodes[i]; Console.WriteLine($"{i}: " + string.Join(" ", n.GetType().GetFields().Select(f => { var v = f.GetValue(n); return f.Name + "=" + (v is System.Collections.IEnumerable e && v is not string ? string.Join(",", e.Cast<object>()) : v); }))); }
    return;
}
if (args[0] == "treetest")
{
    var impl = objs.First(o => o.GetType().Name == "Impl"); var tree = impl.GetType().GetField("m_tree").GetValue(impl);
    var nodes = ((System.Collections.IList)tree.GetType().GetField("m_nodes").GetValue(tree)).Cast<object>().Select(n => (hi: (byte)n.GetType().GetField("m_hiData").GetValue(n), lo: (ushort)n.GetType().GetField("m_loData").GetValue(n), xyz: (byte[])n.GetType().GetField("m_xyz").GetValue(n))).ToArray();
    var dom = tree.GetType().GetField("m_domain").GetValue(tree); var dmin = (Vector4)dom.GetType().GetField("m_min").GetValue(dom); var dmax = (Vector4)dom.GetType().GetField("m_max").GetValue(dom);
    var fmin = new Vector3[nm.m_faces.Count]; var fmax = new Vector3[nm.m_faces.Count];
    for (int f = 0; f < nm.m_faces.Count; f++) { var fc = nm.m_faces[f]; var mn = new Vector3(float.MaxValue); var mx = new Vector3(float.MinValue); for (int e = 0; e < fc.m_numEdges; e++) { var v = nm.m_vertices[nm.m_edges[fc.m_startEdgeIndex + e].m_a]; var p = new Vector3(v.X, v.Y, v.Z); mn = Vector3.Min(mn, p); mx = Vector3.Max(mx, p); } fmin[f] = mn; fmax[f] = mx; }
    foreach (var hiMin in new[] { true, false }) foreach (var mode in new[] { "sq226", "sq225", "lin15", "sq256" })
    {
        int leaves = 0, ok = 0, childOk = 0, childAll = 0; double slack = 0; int faceSeen = 0; var seen = new bool[nm.m_faces.Count];
        float F(int n) => mode switch { "sq226" => n * n / 226f, "sq225" => n * n / 225f, "lin15" => n / 15f, _ => n * n / 256f };
        void Walk(int i, Vector3 pmin, Vector3 pmax)
        {
            var nd = nodes[i]; var ext = pmax - pmin; var mn = pmin; var mx = pmax;
            for (int a = 0; a < 3; a++) { int hiN = nd.xyz[a] >> 4, loN = nd.xyz[a] & 15; float lo = F(hiMin ? hiN : loN) * ext[a], hi = F(hiMin ? loN : hiN) * ext[a]; if (a == 0) { mn.X += lo; mx.X -= hi; } else if (a == 1) { mn.Y += lo; mx.Y -= hi; } else { mn.Z += lo; mx.Z -= hi; } }
            int data = ((nd.hi & 0x7F) << 16) | nd.lo;
            if ((nd.hi & 0x80) == 0) { leaves++; if (data < seen.Length && !seen[data]) { seen[data] = true; faceSeen++; } var t = 0.02f; if (data < fmin.Length && fmin[data].X >= mn.X - t && fmin[data].Y >= mn.Y - t && fmin[data].Z >= mn.Z - t && fmax[data].X <= mx.X + t && fmax[data].Y <= mx.Y + t && fmax[data].Z <= mx.Z + t) { ok++; slack += (mx - mn).Length() - (fmax[data] - fmin[data]).Length(); } return; }
            Walk(i + 1, mn, mx); Walk(i + 2 * data, mn, mx);
        }
        Walk(0, new Vector3(dmin.X, dmin.Y, dmin.Z), new Vector3(dmax.X, dmax.Y, dmax.Z));
        Console.WriteLine($"hiMin={hiMin} {mode}: leaves {leaves}, distinct faces {faceSeen}, leaf boxes containing face {ok}, mean slack {(ok > 0 ? slack / ok : 0):0.###}");
    }
    return;
}
if (args[0] == "map")
{
    // map <nav.hkx> <tris.bin> <out.png> x0 z0 x1 z1 cell : top-down: existing nav (blue shades by height), rock walkable tops (green/yellow), nav boundary edges (red)
    var tris = Geo.LoadTris(args[2]); float x0 = float.Parse(args[4]), z0 = float.Parse(args[5]), x1 = float.Parse(args[6]), z1 = float.Parse(args[7]), cs = float.Parse(args[8], System.Globalization.CultureInfo.InvariantCulture);
    int W = (int)((x1 - x0) / cs), H = (int)((z1 - z0) / cs); var rgb = new byte[W * H * 3];
    // nav faces as triangles for column queries
    var navTris = new List<Geo.Tri>(); var V = nm.m_vertices;
    for (int f = 0; f < nm.m_faces.Count; f++) { var fc = nm.m_faces[f]; var p0 = V[nm.m_edges[fc.m_startEdgeIndex].m_a]; for (int e = 1; e + 1 < fc.m_numEdges; e++) { var p1 = V[nm.m_edges[fc.m_startEdgeIndex + e].m_a]; var p2 = V[nm.m_edges[fc.m_startEdgeIndex + e + 1].m_a]; var a = new Vector3(p0.X, p0.Y, p0.Z); var b = new Vector3(p1.X, p1.Y, p1.Z); var c = new Vector3(p2.X, p2.Y, p2.Z); if (MathF.Max(a.X, MathF.Max(b.X, c.X)) < x0 || MathF.Min(a.X, MathF.Min(b.X, c.X)) > x1 || MathF.Max(a.Z, MathF.Max(b.Z, c.Z)) < z0 || MathF.Min(a.Z, MathF.Min(b.Z, c.Z)) > z1) continue; navTris.Add(new Geo.Tri(f, a, b, c, Vector3.UnitY)); } }
    int walk = 0, covered = 0;
    for (int j = 0; j < H; j++) for (int i = 0; i < W; i++)
    {
        float x = x0 + (i + .5f) * cs, z = z0 + (j + .5f) * cs; int o = ((H - 1 - j) * W + i) * 3;
        var nav = Geo.Column(navTris, x, z).Select(c => c.y).Where(y => y > 0).ToList();
        var col = Geo.Column(tris, x, z).ToList();
        // walkable rock tops: upward facing rock (assets 0-2) surface with no geometry/nav ceiling within 1.8 m and no nav within 0.6 m
        float best = float.NaN;
        foreach (var c in col.Where(c => c.a <= 2 && c.ny > 0.64f).OrderByDescending(c => c.y))
        {
            if (col.Any(q => q.y > c.y + 0.05f && q.y < c.y + 1.8f)) continue;
            if (nav.Any(y => y > c.y + 0.6f && y < c.y + 1.8f)) continue;
            best = c.y; break;
        }
        bool navNear = !float.IsNaN(best) && nav.Any(y => MathF.Abs(y - best) < 0.6f);
        if (!float.IsNaN(best) && !navNear) { walk++; byte g = (byte)Math.Clamp(80 + (best - 10) * 7, 80, 255); rgb[o] = g; rgb[o + 1] = 255; rgb[o + 2] = 0; }
        else if (!float.IsNaN(best)) { covered++; rgb[o] = 0; rgb[o + 1] = 120; rgb[o + 2] = 0; }
        else if (nav.Count > 0) { float y = nav.Max(); byte b = (byte)Math.Clamp(60 + (y - 5) * 6, 60, 255); rgb[o] = (byte)(b / 3); rgb[o + 1] = (byte)(b / 3); rgb[o + 2] = b; }
        else if (col.Count > 0) { rgb[o] = 90; rgb[o + 1] = 60; rgb[o + 2] = 40; }
    }
    // boundary edges
    for (int e = 0; e < nm.m_edges.Count; e++)
    {
        var ed = nm.m_edges[e]; if (ed.m_oppositeFace != 0xFFFFFFFF) continue; var a = V[ed.m_a]; var b = V[ed.m_b];
        if (MathF.Max(a.X, b.X) < x0 || MathF.Min(a.X, b.X) > x1 || MathF.Max(a.Z, b.Z) < z0 || MathF.Min(a.Z, b.Z) > z1) continue;
        for (float t = 0; t <= 1; t += 0.02f) { float x = a.X + (b.X - a.X) * t, z = a.Z + (b.Z - a.Z) * t; int i = (int)((x - x0) / cs), j = (int)((z - z0) / cs); if (i < 0 || j < 0 || i >= W || j >= H) continue; int o = ((H - 1 - j) * W + i) * 3; float y = a.Y + (b.Y - a.Y) * t; rgb[o] = 255; rgb[o + 1] = (byte)(y > 30 ? 255 : y > 20 ? 128 : 0); rgb[o + 2] = (byte)(y > 30 ? 255 : 0); }
    }
    Geo.Png(args[3], W, H, rgb);
    Console.WriteLine($"{W}x{H}; walkable new cells {walk}, rock tops already covered by nav {covered}");
    return;
}
if (args[0] == "profile")
{
    // profile <nav.hkx> <tris.bin> x z [x z ...] : nav heights and asset surfaces (y/ny/asset) in each column
    var tris = Geo.LoadTris(args[2]); var V = nm.m_vertices; var navTris = new List<Geo.Tri>();
    for (int f = 0; f < nm.m_faces.Count; f++) { var fc = nm.m_faces[f]; var p0 = V[nm.m_edges[fc.m_startEdgeIndex].m_a]; for (int e = 1; e + 1 < fc.m_numEdges; e++) { var p1 = V[nm.m_edges[fc.m_startEdgeIndex + e].m_a]; var p2 = V[nm.m_edges[fc.m_startEdgeIndex + e + 1].m_a]; navTris.Add(new Geo.Tri(f, new(p0.X, p0.Y, p0.Z), new(p1.X, p1.Y, p1.Z), new(p2.X, p2.Y, p2.Z), Vector3.UnitY)); } }
    var inv = System.Globalization.CultureInfo.InvariantCulture;
    for (int k = 3; k + 1 < args.Length; k += 2)
    {
        float x = float.Parse(args[k], inv), z = float.Parse(args[k + 1], inv);
        var nav = Geo.Column(navTris, x, z).Select(c => $"{c.y:0.0}(f{c.a})");
        var col = Geo.Column(tris, x, z).OrderByDescending(c => c.y).Select(c => $"{c.y:0.00}/{c.ny:0.0}/a{c.a}");
        Console.WriteLine($"({x:0.#},{z:0.#}) nav: {string.Join(" ", nav)} | assets: {string.Join(" ", col)}");
    }
    return;
}
if (args[0] == "assetcover")
{
    // assetcover <nav.hkx> <tris.bin> <id,id,...> : share of each asset's up-facing collision (ny>0.6, 0.5 m samples) that has a nav face within 0.8 m above/below
    var tl = Geo.LoadTris(args[2]); var ids = args[3].Split(',').Select(int.Parse).ToHashSet(); var V = nm.m_vertices;
    var navTris = new List<Geo.Tri>();
    for (int f2 = 0; f2 < nm.m_faces.Count; f2++) { var fc = nm.m_faces[f2]; var p0 = V[nm.m_edges[fc.m_startEdgeIndex].m_a]; for (int e = 1; e + 1 < fc.m_numEdges; e++) { var p1 = V[nm.m_edges[fc.m_startEdgeIndex + e].m_a]; var p2 = V[nm.m_edges[fc.m_startEdgeIndex + e + 1].m_a]; navTris.Add(new Geo.Tri(f2, new Vector3(p0.X, p0.Y, p0.Z), new Vector3(p1.X, p1.Y, p1.Z), new Vector3(p2.X, p2.Y, p2.Z), Vector3.UnitY)); } }
    var ng = new Geo.TriGrid(navTris, 2f);
    foreach (var g in tl.Where(t => ids.Contains(t.A)).GroupBy(t => t.A))
    {
        int n = 0, hit = 0;
        foreach (var t in g.Where(t => t.N.Y > float.Parse(Environment.GetEnvironmentVariable("AC_NY") ?? "0.6", System.Globalization.CultureInfo.InvariantCulture)))
        {
            var mn = Vector3.Min(t.P0, Vector3.Min(t.P1, t.P2)); var mx = Vector3.Max(t.P0, Vector3.Max(t.P1, t.P2));
            for (float x = mn.X; x <= mx.X; x += 0.5f) for (float z = mn.Z; z <= mx.Z; z += 0.5f)
                foreach (var q in Geo.Column(new List<Geo.Tri> { t }, x, z)) { n++; if (ng.Column(x, z).Any(c => MathF.Abs(c.y - q.y) < 0.8f)) hit++; }
        }
        Console.WriteLine($"asset {g.Key}: up samples {n}, covered by nav {hit} ({(n > 0 ? 100.0 * hit / n : 0):0}%)");
    }
    return;
}
if (args[0] == "map2")
{
    // map2 <nav.hkx> <out.png> x0 z0 x1 z1 cell <tris.bin...> : walkable collision floors (headroom 1.8) not covered by nav = yellow..green by height, covered = dark green, nav only = blue, boundary edges red/white
    var inv = System.Globalization.CultureInfo.InvariantCulture; float x0 = float.Parse(args[3], inv), z0 = float.Parse(args[4], inv), x1 = float.Parse(args[5], inv), z1 = float.Parse(args[6], inv), cs = float.Parse(args[7], inv);
    var tris = args.Skip(8).SelectMany(Geo.LoadTris).Where(t => !(t.A >= 1003 && t.A <= 1006) && MathF.Max(t.P0.X, MathF.Max(t.P1.X, t.P2.X)) >= x0 && MathF.Min(t.P0.X, MathF.Min(t.P1.X, t.P2.X)) <= x1 && MathF.Max(t.P0.Z, MathF.Max(t.P1.Z, t.P2.Z)) >= z0 && MathF.Min(t.P0.Z, MathF.Min(t.P1.Z, t.P2.Z)) <= z1).ToList();
    var grid = new Geo.TriGrid(tris, 2f);
    int W = (int)((x1 - x0) / cs), H = (int)((z1 - z0) / cs); var rgb = new byte[W * H * 3]; var V = nm.m_vertices;
    var navTris = new List<Geo.Tri>();
    for (int f = 0; f < nm.m_faces.Count; f++) { var fc = nm.m_faces[f]; var p0 = V[nm.m_edges[fc.m_startEdgeIndex].m_a]; for (int e = 1; e + 1 < fc.m_numEdges; e++) { var p1 = V[nm.m_edges[fc.m_startEdgeIndex + e].m_a]; var p2 = V[nm.m_edges[fc.m_startEdgeIndex + e + 1].m_a]; var a = new Vector3(p0.X, p0.Y, p0.Z); var b = new Vector3(p1.X, p1.Y, p1.Z); var c = new Vector3(p2.X, p2.Y, p2.Z); if (MathF.Max(a.X, MathF.Max(b.X, c.X)) < x0 || MathF.Min(a.X, MathF.Min(b.X, c.X)) > x1 || MathF.Max(a.Z, MathF.Max(b.Z, c.Z)) < z0 || MathF.Min(a.Z, MathF.Min(b.Z, c.Z)) > z1) continue; navTris.Add(new Geo.Tri(f, a, b, c, Vector3.UnitY)); } }
    var navGrid = new Geo.TriGrid(navTris, 2f);
    int fresh = 0;
    for (int j = 0; j < H; j++) for (int i = 0; i < W; i++)
    {
        float x = x0 + (i + .5f) * cs, z = z0 + (j + .5f) * cs; int o = ((H - 1 - j) * W + i) * 3;
        float yLo = float.Parse(Environment.GetEnvironmentVariable("YLO") ?? "-1000", inv), yHi = float.Parse(Environment.GetEnvironmentVariable("YHI") ?? "1000", inv);
        var col = grid.Column(x, z).OrderBy(c => c.y).ToList(); var nav = navGrid.Column(x, z).Select(c => c.y).Where(y => y >= yLo && y <= yHi).ToList();
        // highest walkable floor with headroom
        float best = float.NaN;
        for (int k = col.Count - 1; k >= 0; k--) { var c = col[k]; if (c.ny < 0.64f || c.y < yLo || c.y > yHi) continue; bool clear = !col.Any(q => q.y > c.y + 0.05f && q.y < c.y + 1.8f); if (clear) { best = c.y; break; } }
        bool covered = !float.IsNaN(best) && nav.Any(y => MathF.Abs(y - best) < 0.7f);
        if (!float.IsNaN(best) && !covered && best > yLo) { fresh++; float hgt = Math.Clamp((best - yLo) / MathF.Max(1, yHi - yLo), 0, 1); rgb[o] = (byte)(255 * hgt); rgb[o + 1] = 255; rgb[o + 2] = 0; }
        else if (covered) { rgb[o] = 0; rgb[o + 1] = 90; rgb[o + 2] = 0; }
        else if (nav.Count > 0) { float y = nav.Max(); byte b = (byte)Math.Clamp(60 + (y - 5) * 5, 60, 255); rgb[o] = (byte)(b / 4); rgb[o + 1] = (byte)(b / 4); rgb[o + 2] = b; }
        else if (col.Any(c => c.y >= yLo && c.y <= yHi)) { rgb[o] = 70; rgb[o + 1] = 45; rgb[o + 2] = 30; }
    }
    for (int e = 0; e < nm.m_edges.Count; e++)
    {
        var ed = nm.m_edges[e]; if (ed.m_oppositeFace != 0xFFFFFFFF) continue; var a = V[ed.m_a]; var b = V[ed.m_b];
        if (MathF.Max(a.X, b.X) < x0 || MathF.Min(a.X, b.X) > x1 || MathF.Max(a.Z, b.Z) < z0 || MathF.Min(a.Z, b.Z) > z1 || a.Y < float.Parse(Environment.GetEnvironmentVariable("YLO") ?? "15", inv)) continue;
        for (float t = 0; t <= 1; t += 0.02f) { float x = a.X + (b.X - a.X) * t, z = a.Z + (b.Z - a.Z) * t; int i = (int)((x - x0) / cs), j = (int)((z - z0) / cs); if (i < 0 || j < 0 || i >= W || j >= H) continue; int o = ((H - 1 - j) * W + i) * 3; rgb[o] = 255; rgb[o + 1] = 0; rgb[o + 2] = 0; }
    }
    // enemies (white dots)
    foreach (var (ex, ez) in new[] { (120.98f, -52.71f), (129.28f, -11.85f), (123.98f, -6.24f), (121.01f, -18.03f) }) { int i = (int)((ex - x0) / cs), j = (int)((ez - z0) / cs); for (int dy = -3; dy <= 3; dy++) for (int dx = -3; dx <= 3; dx++) { int ii = i + dx, jj = j + dy; if (ii < 0 || jj < 0 || ii >= W || jj >= H) continue; int o = ((H - 1 - jj) * W + ii) * 3; rgb[o] = rgb[o + 1] = rgb[o + 2] = 255; } }
    Geo.Png(args[2], W, H, rgb);
    Console.WriteLine($"{W}x{H}; collision tris {tris.Count}; walkable floor cells without nav (y>0): {fresh}");
    return;
}
if (args[0] == "fit")
{
    // fit <nav.hkx> x0 z0 x1 z1 ymin <tris.bin...> : sample nav face centroids in box above ymin; share with a collision floor within 0.35 m (by asset id)
    var inv = System.Globalization.CultureInfo.InvariantCulture; float x0 = float.Parse(args[2], inv), z0 = float.Parse(args[3], inv), x1 = float.Parse(args[4], inv), z1 = float.Parse(args[5], inv), ymin = float.Parse(args[6], inv);
    var tris = args.Skip(7).SelectMany(Geo.LoadTris).ToList(); var grid = new Geo.TriGrid(tris, 2f); var V = nm.m_vertices;
    int n = 0, hit = 0; var byAsset = new Dictionary<int, int>(); var miss = new List<string>();
    for (int f = 0; f < nm.m_faces.Count; f++)
    {
        var fc = nm.m_faces[f]; float cx = 0, cy = 0, cz = 0; for (int e = 0; e < fc.m_numEdges; e++) { var v = V[nm.m_edges[fc.m_startEdgeIndex + e].m_a]; cx += v.X; cy += v.Y; cz += v.Z; }
        cx /= fc.m_numEdges; cy /= fc.m_numEdges; cz /= fc.m_numEdges; if (cx < x0 || cx > x1 || cz < z0 || cz > z1 || cy < ymin) continue; n++;
        var c = grid.Column(cx, cz).Where(q => MathF.Abs(q.y - cy) < 0.35f).ToList();
        if (c.Count > 0) { hit++; foreach (var a in c.Select(q => q.a).Distinct()) byAsset[a] = byAsset.GetValueOrDefault(a) + 1; } else if (miss.Count < 12) miss.Add($"({cx:0.#},{cy:0.#},{cz:0.#})");
    }
    Console.WriteLine($"nav faces sampled {n}, with collision floor within 0.35 m: {hit}");
    Console.WriteLine("top assets: " + string.Join(", ", byAsset.OrderByDescending(k => k.Value).Take(12).Select(k => $"{k.Key}:{k.Value}")));
    Console.WriteLine("misses: " + string.Join(" ", miss));
    return;
}
if (args[0] == "clr")
{
    var cache = objs.OfType<hkaiNavMeshClearanceCache>().First();
    var hist = new Dictionary<string, int>();
    for (int f = 0; f < nm.m_faces.Count; f++)
    {
        var fc = nm.m_faces[f]; uint next = f + 1 < nm.m_faces.Count ? cache.m_faceOffsets[f + 1] : (uint)cache.m_edgePairClearances.Count;
        int cnt = (int)(next - cache.m_faceOffsets[f]); int trav = 0;
        for (int e = 0; e < fc.m_numEdges; e++) if (nm.m_edges[fc.m_startEdgeIndex + e].m_oppositeFace != 0xFFFFFFFF) trav++;
        var key = $"edges={fc.m_numEdges} trav={trav} -> {cnt}"; hist[key] = hist.GetValueOrDefault(key) + 1;
    }
    foreach (var kv in hist.OrderBy(k => k.Key)) Console.WriteLine($"{kv.Key}: {kv.Value}");
    Console.WriteLine($"caches: {objs.OfType<hkaiNavMeshClearanceCache>().Count()}; values: " + string.Join(" ", objs.OfType<hkaiNavMeshClearanceCache>().Select(c => $"ceil={c.m_clearanceCeiling} faces={c.m_faceOffsets.Count} pairs={c.m_edgePairClearances.Count} mcp={c.m_mcpData.Count} vtx={c.m_vertexClearances.Count} unc={c.m_uncalculatedFacesLowerBound}")));
    return;
}

























