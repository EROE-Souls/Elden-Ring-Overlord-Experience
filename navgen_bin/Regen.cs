using System.Numerics;
using HKLib.hk2018;
using HKLib.hk2018.hkcdCompressedAabbCodecs;
using HKLib.hk2018.hkcdStaticTree;

static class Regen
{
    const float CS = 0.5f;          // grid cell
    const float HEAD = 1.8f;        // headroom
    const float STEP = 0.6f;        // max height step between neighbouring cells
    const float ATTACH = 0.9f;      // max gap for stitching new boundary to old boundary

    record OldFace(int Index, List<int> Verts, Vector3 Min, Vector3 Max, Vector3 C);

    static Vector3 V3(Vector4 v) => new(v.X, v.Y, v.Z);
    static float Area(IList<Vector3> p) { float a = 0; for (int i = 0; i < p.Count; i++) { var q = p[(i + 1) % p.Count]; a += p[i].X * q.Z - q.X * p[i].Z; } return a / 2; }

    static bool StableEdges => Environment.GetEnvironmentVariable("REGEN_STABLE_EDGES") != null;
    static HashSet<(int, int, int)> dropCells;
    public static void Run(List<IHavokObject> objs, hkaiNavMesh nm, string[] args, HKLib.Serialization.hk2018.Binary.HavokBinarySerializer ser)
    {
        // regen <nav.hkx> <out.hkx|-> <changed_col.bin> <removed_col.bin> x0 z0 x1 z1 ylo yhi <geom tris...>
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        float X0 = float.Parse(args[5], inv), Z0 = float.Parse(args[6], inv), X1 = float.Parse(args[7], inv), Z1 = float.Parse(args[8], inv), YLO = float.Parse(args[9], inv), YHI = float.Parse(args[10], inv);
        var skipIds = (Environment.GetEnvironmentVariable("REGEN_SKIPIDS") ?? "1003,1004,1005,1006").Split(",").Select(int.Parse).ToHashSet();
        var geom = args.Skip(11).SelectMany(Geo.LoadTris).Where(t => !skipIds.Contains(t.A)).Where(t => MathF.Max(t.P0.X, MathF.Max(t.P1.X, t.P2.X)) >= X0 - 5 && MathF.Min(t.P0.X, MathF.Min(t.P1.X, t.P2.X)) <= X1 + 5 && MathF.Max(t.P0.Z, MathF.Max(t.P1.Z, t.P2.Z)) >= Z0 - 5 && MathF.Min(t.P0.Z, MathF.Min(t.P1.Z, t.P2.Z)) <= Z1 + 5).ToList();
        var G = new Geo.TriGrid(geom, 2f);
        // mask = xz boxes of changed/removed assets (expanded), clipped to the region
        var rects = new List<(float x0, float z0, float x1, float z1, float y0, float y1)>();
        foreach (var (file, margin) in args[3].Split(";").Select(f => (f, 2.5f)).Concat(args[4].Split(";").Select(f => (f, 2.0f))))
            foreach (var g in Geo.LoadTris(file).GroupBy(t => t.A))
            {
                var pts = g.SelectMany(t => new[] { t.P0, t.P1, t.P2 }).ToList();
                if (pts.Max(p => p.Y) < YLO - 1 || pts.Min(p => p.Y) > YHI + 1) continue;
                rects.Add((pts.Min(p => p.X) - margin, pts.Min(p => p.Z) - margin, pts.Max(p => p.X) + margin, pts.Max(p => p.Z) + margin, pts.Min(p => p.Y) - 2f, pts.Max(p => p.Y) + 2f));
            }
        bool InMask(float x, float z, float y) => x >= X0 && x <= X1 && z >= Z0 && z <= Z1 && rects.Any(r => x >= r.x0 && x <= r.x1 && z >= r.z0 && z <= r.z1 && y >= r.y0 && y <= r.y1);
        bool InMaskXZ(float x, float z) => x >= X0 && x <= X1 && z >= Z0 && z <= Z1 && rects.Any(r => x >= r.x0 && x <= r.x1 && z >= r.z0 && z <= r.z1);
        Console.WriteLine($"geometry {geom.Count} tris, mask rects {rects.Count}");

        var V = nm.m_vertices; var E = nm.m_edges; var F = nm.m_faces;
        // winding of existing faces
        int pos = 0, neg = 0;
        for (int f = 0; f < F.Count; f += 7) { var p = Enumerable.Range(0, F[f].m_numEdges).Select(e => V3(V[E[F[f].m_startEdgeIndex + e].m_a])).ToList(); if (Area(p) > 0) pos++; else neg++; }
        float W = pos > neg ? 1 : -1; Console.WriteLine($"face winding sign {W} ({pos}/{neg})");

        // ---- 1. classify old faces inside the mask
        var oldFaces = new List<OldFace>();
        for (int f = 0; f < F.Count; f++)
        {
            var vs = Enumerable.Range(0, F[f].m_numEdges).Select(e => E[F[f].m_startEdgeIndex + e].m_a).ToList(); var ps = vs.Select(i => V3(V[i])).ToList();
            var mn = ps.Aggregate(Vector3.Min); var mx = ps.Aggregate(Vector3.Max); var c = ps.Aggregate(Vector3.Zero, (s, p) => s + p) / ps.Count;
            oldFaces.Add(new OldFace(f, vs, mn, mx, c));
        }
        var removed = new bool[F.Count]; int nBlocked = 0, nFloat = 0, nInside = 0;
        // faces that own user edges or are targets of user edges are never removed
        var protectedFace = new HashSet<int>();
        for (int f = 0; f < F.Count; f++) if (F[f].m_numUserEdges > 0) { protectedFace.Add(f); for (int u = 0; u < F[f].m_numUserEdges; u++) { var ue = E[F[f].m_startUserEdgeIndex + u]; if (ue.m_oppositeFace != 0xFFFFFFFF) protectedFace.Add((int)ue.m_oppositeFace); } }
        foreach (var pf in (Environment.GetEnvironmentVariable("REGEN_PROTECT") ?? "").Split(",", StringSplitOptions.RemoveEmptyEntries)) protectedFace.Add(int.Parse(pf));
        Console.WriteLine($"faces with user edges: {F.Count(x => x.m_numUserEdges > 0)}, protected {protectedFace.Count}");
        foreach (var of in oldFaces)
        {
            if (protectedFace.Contains(of.Index)) continue;
            if (of.Verts.Any(i => MathF.Abs(V[i].X) > 127.5f || MathF.Abs(V[i].Z) > 127.5f)) continue; // tile border faces connect to the neighbour tile
            if (of.C.Y < YLO || of.C.Y > YHI || !InMask(of.C.X, of.C.Z, of.C.Y)) continue;
            var samples = new List<Vector3> { of.C }; samples.AddRange(of.Verts.Select(i => (V3(V[i]) + of.C) / 2));
            int blocked = 0, floor = 0; bool cBlocked = false;
            foreach (var s in samples)
            {
                var col = G.Column(s.X, s.Z).ToList();
                bool b = col.Any(q => q.y > s.Y + 0.35f && q.y < s.Y + 1.6f); if (b) { blocked++; if (s == of.C) cBlocked = true; }
                if (col.Any(q => q.ny > 0.5f && q.y > s.Y - 0.6f && q.y < s.Y + 0.4f)) floor++;
            }
            if (of.Verts.All(i => InMask(V[i].X, V[i].Z, V[i].Y))) { removed[of.Index] = true; nInside++; }
            else if (cBlocked || blocked * 2 >= samples.Count) { removed[of.Index] = true; nBlocked++; }
            else if (floor * 4 <= samples.Count) { removed[of.Index] = true; nFloat++; }
        }
        Console.WriteLine($"old faces removed: inside mask {nInside}, obstructed {nBlocked}, unsupported {nFloat}; their faceData values: {string.Join(",", Enumerable.Range(0, F.Count).Where(f => removed[f]).Select(f => nm.m_faceData[f]).Distinct())}; edgeData: {string.Join(",", Enumerable.Range(0, F.Count).Where(f => removed[f]).SelectMany(f => Enumerable.Range(F[f].m_startEdgeIndex, F[f].m_numEdges)).Select(e => nm.m_edgeData[e]).Distinct())}; clusterIndex: {string.Join(",", Enumerable.Range(0, F.Count).Where(f => removed[f]).Select(f => F[f].m_clusterIndex).Distinct())}");

        // spatial index of kept old faces
        var kept = oldFaces.Where(o => !removed[o.Index]).ToList();
        var faceGrid = new Dictionary<(int, int), List<OldFace>>();
        foreach (var o in kept) { if (o.Max.X < X0 - 3 || o.Min.X > X1 + 3 || o.Max.Z < Z0 - 3 || o.Min.Z > Z1 + 3) continue; for (int i = (int)MathF.Floor(o.Min.X / 2); i <= (int)MathF.Floor(o.Max.X / 2); i++) for (int j = (int)MathF.Floor(o.Min.Z / 2); j <= (int)MathF.Floor(o.Max.Z / 2); j++) { if (!faceGrid.TryGetValue((i, j), out var l)) faceGrid[(i, j)] = l = new(); l.Add(o); } }
        // other navmesh pieces that already cover ground (REGEN_COVER=a.hkx;b.hkx): new cells are not generated on top of them
        var coverGrid = new Dictionary<(int, int), List<List<Vector3>>>(); int coverPolys = 0;
        foreach (var cf in (Environment.GetEnvironmentVariable("REGEN_COVER") ?? "").Split(";", StringSplitOptions.RemoveEmptyEntries))
        {
            List<IHavokObject> co; using (var fs = File.OpenRead(cf)) co = ser.ReadAllObjects(fs).ToList(); var cn = co.OfType<hkaiNavMesh>().First();
            foreach (var fc in cn.m_faces)
            {
                var pp = new List<Vector3>(); for (int k = fc.m_startEdgeIndex; k < fc.m_startEdgeIndex + fc.m_numEdges; k++) pp.Add(V3(cn.m_vertices[cn.m_edges[k].m_a]));
                if (pp.Count < 3) continue; float mnx = pp.Min(p => p.X), mxx = pp.Max(p => p.X), mnz = pp.Min(p => p.Z), mxz = pp.Max(p => p.Z);
                if (mxx < X0 - 3 || mnx > X1 + 3 || mxz < Z0 - 3 || mnz > Z1 + 3) continue; coverPolys++;
                for (int ci = (int)MathF.Floor(mnx / 2); ci <= (int)MathF.Floor(mxx / 2); ci++) for (int cj = (int)MathF.Floor(mnz / 2); cj <= (int)MathF.Floor(mxz / 2); cj++) { if (!coverGrid.TryGetValue((ci, cj), out var cl)) coverGrid[(ci, cj)] = cl = new(); cl.Add(pp); }
            }
        }
        if (coverPolys > 0) Console.WriteLine($"cover faces from other navmeshes: {coverPolys}");
        float? CoverAt(float x, float z, float y)
        {
            if (!coverGrid.TryGetValue(((int)MathF.Floor(x / 2), (int)MathF.Floor(z / 2)), out var cl2)) return null;
            foreach (var p in cl2) for (int t = 1; t + 1 < p.Count; t++)
            {
                var a = p[0]; var b = p[t]; var c = p[t + 1]; float d = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z); if (MathF.Abs(d) < 1e-9f) continue;
                float l0 = ((b.Z - c.Z) * (x - c.X) + (c.X - b.X) * (z - c.Z)) / d, l1 = ((c.Z - a.Z) * (x - c.X) + (a.X - c.X) * (z - c.Z)) / d, l2 = 1 - l0 - l1;
                if (l0 < -1e-4f || l1 < -1e-4f || l2 < -1e-4f) continue; float h = l0 * a.Y + l1 * b.Y + l2 * c.Y; if (MathF.Abs(h - y) < 0.8f) return h;
            }
            return null;
        }
        float? OldHeightAt(float x, float z, float y)
        {
            var cov = CoverAt(x, z, y); if (cov != null) return cov;
            if (!faceGrid.TryGetValue(((int)MathF.Floor(x / 2), (int)MathF.Floor(z / 2)), out var l)) return null;
            foreach (var o in l)
            {
                var p = o.Verts.Select(i => V3(V[i])).ToList();
                for (int t = 1; t + 1 < p.Count; t++)
                {
                    var a = p[0]; var b = p[t]; var c = p[t + 1]; float d = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z); if (MathF.Abs(d) < 1e-9f) continue;
                    float l0 = ((b.Z - c.Z) * (x - c.X) + (c.X - b.X) * (z - c.Z)) / d, l1 = ((c.Z - a.Z) * (x - c.X) + (a.X - c.X) * (z - c.Z)) / d, l2 = 1 - l0 - l1;
                    if (l0 < -1e-4f || l1 < -1e-4f || l2 < -1e-4f) continue; float h = l0 * a.Y + l1 * b.Y + l2 * c.Y; if (MathF.Abs(h - y) < 0.8f) return h;
                }
            }
            return null;
        }

        if (Environment.GetEnvironmentVariable("REGEN_PROBE") is string pr)
        {
            var pp = pr.Split(',').Select(v => float.Parse(v, inv)).ToArray(); float x = pp[0], z = pp[1];
            Console.WriteLine($"probe ({x},{z}): inMaskXZ {InMaskXZ(x, z)}; rects containing: {rects.Count(r => x >= r.x0 && x <= r.x1 && z >= r.z0 && z <= r.z1)}");
            foreach (var q in G.Column(x, z).OrderByDescending(q => q.y)) Console.WriteLine($"   surf y={q.y:0.00} ny={q.ny:0.00} a={q.a} headroomBlocked={G.Column(x, z).Any(o => o.y > q.y + 0.1f && o.y < q.y + HEAD)} oldNav={OldHeightAt(x, z, q.y)}");
        }
        // ---- 2. walkable cells
        var nfEnv = Environment.GetEnvironmentVariable("REGEN_NOFLOOR") ?? ""; if (nfEnv.StartsWith("@")) nfEnv = File.ReadAllText(nfEnv[1..]);
        var noFloor = nfEnv.Split(",", StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToHashSet();
        var exBoxes = (Environment.GetEnvironmentVariable("REGEN_EXCLUDE") ?? "").Split(";", StringSplitOptions.RemoveEmptyEntries).Select(b => b.Split(",").Select(v => float.Parse(v, inv)).ToArray()).ToList();
        bool Excluded(float x, float z, float y) => exBoxes.Any(b => x >= b[0] && z >= b[1] && x <= b[2] && z <= b[3] && y >= b[4] && y <= b[5]);
        var lsEnv = Environment.GetEnvironmentVariable("REGEN_LOOSE") ?? ""; if (lsEnv.StartsWith("@")) lsEnv = File.ReadAllText(lsEnv[1..]);
        var loose = lsEnv.Split(",", StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToHashSet();
        int erodeMin = int.Parse(Environment.GetEnvironmentVariable("REGEN_ERODE_MIN") ?? "2");
        Console.WriteLine($"no-floor ids {noFloor.Count}, exclude boxes {exBoxes.Count}, erode when missing >= {erodeMin}");
        int NX = (int)MathF.Ceiling((X1 - X0) / CS), NZ = (int)MathF.Ceiling((Z1 - Z0) / CS);
        var cells = new Dictionary<(int, int), List<float>>(); int nCovered = 0;
        for (int i = 0; i < NX; i++) for (int j = 0; j < NZ; j++)
        {
            float x = X0 + (i + .5f) * CS, z = Z0 + (j + .5f) * CS; if (!InMaskXZ(x, z)) continue;
            var col = G.Column(x, z).OrderByDescending(q => q.y).ToList(); var ys = new List<float>();
            foreach (var q in col)
            {
                if (q.ny < (loose.Contains(q.a) ? 0.34f : 0.6f) || q.y < YLO || q.y > YHI || !InMask(x, z, q.y) || noFloor.Contains(q.a) || Excluded(x, z, q.y)) continue;
                if (col.Any(o => o.y > q.y + 0.1f && o.y < q.y + HEAD)) continue;
                // headroom at 4 inset points too
                bool ok = true; foreach (var (dx, dz) in new[] { (-.2f, -.2f), (.2f, -.2f), (.2f, .2f), (-.2f, .2f) }) if (G.Column(x + dx, z + dz).Any(o => o.y > q.y + 0.4f && o.y < q.y + HEAD)) { ok = false; break; }
                if (!ok) continue;
                if (OldHeightAt(x, z, q.y) != null) { nCovered++; continue; }
                if (!ys.Any(y => MathF.Abs(y - q.y) <= STEP)) ys.Add(q.y);
            }
            if (ys.Count > 0) cells[(i, j)] = ys;
        }
        float? CellAt(int i, int j, float y) { if (!cells.TryGetValue((i, j), out var l)) return null; foreach (var h in l) if (MathF.Abs(h - y) <= STEP) return h; return null; }
        bool Covered(int i, int j, float y) => OldHeightAt(X0 + (i + .5f) * CS, Z0 + (j + .5f) * CS, y) != null;
        // fill single-cell holes: a missing cell whose 4 neighbours (at least 3) agree in height gets their mean height if there is headroom
        int filled = 0;
        for (int pass = 0; pass < 2; pass++)
        {
            var add = new List<((int, int), float)>();
            foreach (var kv in cells) foreach (var y in kv.Value) foreach (var (di, dj) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                    {
                        var k2 = (kv.Key.Item1 + di, kv.Key.Item2 + dj); if (CellAt(k2.Item1, k2.Item2, y) != null) continue;
                        var hs = new List<float>(); foreach (var (ei, ej) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) }) { var h = CellAt(k2.Item1 + ei, k2.Item2 + ej, y); if (h != null) hs.Add(h.Value); }
                        if (hs.Count < 3) continue; float mean = hs.Average(); float cx = X0 + (k2.Item1 + .5f) * CS, cz = Z0 + (k2.Item2 + .5f) * CS;
                        if (Covered(k2.Item1, k2.Item2, mean) || !InMask(cx, cz, mean) || Excluded(cx, cz, mean)) continue;
                        var colh = G.Column(cx, cz).ToList(); if (colh.Any(o => o.y > mean + 0.5f && o.y < mean + HEAD)) continue; if (!colh.Any(o => o.y > mean - 1.0f && o.y < mean + 0.5f)) continue;
                        if (!add.Any(a2 => a2.Item1 == k2 && MathF.Abs(a2.Item2 - mean) < STEP)) add.Add((k2, mean));
                    }
            foreach (var (k2, h) in add) { if (!cells.TryGetValue(k2, out var l2)) cells[k2] = l2 = new(); if (!l2.Any(y => MathF.Abs(y - h) <= STEP)) { l2.Add(h); filled++; } }
        }
        var rawCells = cells.ToDictionary(kv => kv.Key, kv => kv.Value.ToList());
        // erosion: drop cells next to non-walkable space (but not next to existing navmesh)
        var eroded = new List<((int, int), float)>();
        foreach (var kv in cells) foreach (var y in kv.Value)
            {
                var (i, j) = kv.Key; int missing = 0;
                foreach (var (di, dj) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) }) { if (CellAt(i + di, j + dj, y) == null && !Covered(i + di, j + dj, y)) missing++; }
                if (missing >= erodeMin) eroded.Add((kv.Key, y));
            }
        foreach (var (k, y) in eroded) { cells[k].Remove(y); if (cells[k].Count == 0) cells.Remove(k); }
        // components (4-neighbour, step) and removal of tiny islands
        var comp = new Dictionary<((int, int), float), int>(); int nComp = 0; var compSize = new List<int>();
        foreach (var kv in cells) foreach (var y in kv.Value)
            {
                if (comp.ContainsKey((kv.Key, y))) continue; var q = new Queue<((int, int), float)>(); q.Enqueue((kv.Key, y)); comp[(kv.Key, y)] = nComp; int size = 0;
                while (q.Count > 0) { var ((i, j), h) = q.Dequeue(); size++; foreach (var (di, dj) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) }) { var nh = CellAt(i + di, j + dj, h); if (nh == null) continue; var key = ((i + di, j + dj), nh.Value); if (comp.ContainsKey(key)) continue; comp[key] = nComp; q.Enqueue(key); } }
                compSize.Add(size); nComp++;
            }
        var cellList = comp.Where(kv => compSize[kv.Value] >= int.Parse(Environment.GetEnvironmentVariable("REGEN_MINISLAND") ?? "6")).Select(kv => (i: kv.Key.Item1.Item1, j: kv.Key.Item1.Item2, y: kv.Key.Item2, c: kv.Value)).ToList();
        Console.WriteLine($"cells: holes filled {filled}, covered by old nav {nCovered}, eroded {eroded.Count}, kept {cellList.Count} in {cellList.Select(c => c.c).Distinct().Count()} components");
        if (dropCells != null) { int before = cellList.Count; cellList = cellList.Where(c => !dropCells.Contains((c.i, c.j, (int)MathF.Round(c.y * 10)))).ToList(); Console.WriteLine($"second pass: dropped {before - cellList.Count} cells of unconnected components"); }
        cellList = cellList.GroupBy(c => (c.i, c.j, c.c)).Select(g => g.OrderByDescending(c => c.y).First()).ToList(); // one cell per column and component
        var cellSet = cellList.ToDictionary(c => (c.i, c.j, c.c), c => c.y);

        // ---- 3. vertices and faces for cells
        var verts = V.ToList(); int oldVertCount = verts.Count;
        var cornerIdx = new Dictionary<(int, int, int), int>();
        int Corner(int ci, int cj, int c)
        {
            if (cornerIdx.TryGetValue((ci, cj, c), out var idx)) return idx;
            float sum = 0; int n = 0; foreach (var (di, dj) in new[] { (0, 0), (-1, 0), (0, -1), (-1, -1) }) if (cellSet.TryGetValue((ci + di, cj + dj, c), out var h)) { sum += h; n++; }
            verts.Add(new Vector4(X0 + ci * CS, sum / n + 0.02f, Z0 + cj * CS, 1)); return cornerIdx[(ci, cj, c)] = verts.Count - 1;
        }
        var newFaces = new List<List<int>>(); var faceIsCell = new List<bool>();
        foreach (var c in cellList)
        {
            var q = new List<int> { Corner(c.i, c.j, c.c), Corner(c.i + 1, c.j, c.c), Corner(c.i + 1, c.j + 1, c.c), Corner(c.i, c.j + 1, c.c) };
            if (W < 0) q.Reverse(); newFaces.Add(q); faceIsCell.Add(true);
        }

        // ---- 4. stitching: nearest-vertex zipper between new boundary and old boundary
        var oldBoundary = new List<(int a, int b, int face)>();
        foreach (var o in kept)
        {
            if (o.Max.X < X0 - 2 || o.Min.X > X1 + 2 || o.Max.Z < Z0 - 2 || o.Min.Z > Z1 + 2 || o.C.Y < YLO - 2 || o.C.Y > YHI + 2) continue;
            var fc = F[o.Index];
            for (int e = 0; e < fc.m_numEdges; e++) { var ed = E[fc.m_startEdgeIndex + e]; bool isOpen = ed.m_oppositeFace == 0xFFFFFFFF || removed[ed.m_oppositeFace]; if (isOpen) oldBoundary.Add((ed.m_a, ed.m_b, o.Index)); }
        }
        var cellEdgeCount = new Dictionary<(int, int), int>();
        foreach (var f in newFaces) for (int k = 0; k < f.Count; k++) { var key = (f[k], f[(k + 1) % f.Count]); cellEdgeCount[key] = cellEdgeCount.GetValueOrDefault(key) + 1; }
        var newBoundary = cellEdgeCount.Keys.Where(k => !cellEdgeCount.ContainsKey((k.Item2, k.Item1))).ToList();
        // projection stitching: every new boundary vertex near an open old edge is projected onto it; old edges are subdivided at the projections
        oldBoundary = oldBoundary.Where(e => !(OnBorder(V3(verts[e.a])) && OnBorder(V3(verts[e.b])))).ToList();
        static bool OnBorder(Vector3 p) => Environment.GetEnvironmentVariable("REGEN_NOTILE") == null && (MathF.Abs(p.X) > 127.9f || MathF.Abs(p.Z) > 127.9f);
        const int MAXEDGES = 11; // vanilla maximum of edges per face in this tile
        var raw = new Dictionary<int, (int edge, float t)>(); // new boundary vertex -> nearest open old edge and parameter
        var newBV = newBoundary.SelectMany(e => new[] { e.Item1, e.Item2 }).Distinct().ToList();
        foreach (var nv in newBV)
        {
            var p = V3(verts[nv]); float best = 1.0f; int bi = -1; float bt = 0;
            for (int k = 0; k < oldBoundary.Count; k++)
            {
                var a = V3(verts[oldBoundary[k].a]); var b = V3(verts[oldBoundary[k].b]); var ab = new Vector2(b.X - a.X, b.Z - a.Z); var ap = new Vector2(p.X - a.X, p.Z - a.Z);
                float t = Math.Clamp(Vector2.Dot(ap, ab) / MathF.Max(ab.LengthSquared(), 1e-9f), 0, 1); var cpt = a + (b - a) * t;
                float dxz = new Vector2(p.X - cpt.X, p.Z - cpt.Z).Length(); if (MathF.Abs(p.Y - cpt.Y) > 0.6f) continue; if (dxz < best) { best = dxz; bi = k; bt = t; }
            }
            if (bi >= 0) raw[nv] = (bi, bt);
        }
        // per old face: how many split points its open edges may get so the face stays within MAXEDGES
        var splits = new Dictionary<int, List<(float t, int v)>>();
        foreach (var g in raw.Values.GroupBy(r => oldBoundary[r.edge].face))
        {
            int budget = StableEdges ? 0 : Math.Max(0, MAXEDGES - F[g.Key].m_numEdges);
            var byEdge = g.GroupBy(r => r.edge).Select(e => (edge: e.Key, len: (V3(verts[oldBoundary[e.Key].b]) - V3(verts[oldBoundary[e.Key].a])).Length(), ts: e.Select(r => r.t).Where(t => t > 0.02f && t < 0.98f).Distinct().OrderBy(t => t).ToList())).OrderByDescending(e => e.len).ToList();
            float sumLen = byEdge.Sum(e => e.len);
            foreach (var e in byEdge)
            {
                int quota = Math.Min(budget, Math.Min(e.ts.Count, (int)MathF.Ceiling(budget * e.len / MathF.Max(sumLen, 1e-6f)))); budget -= quota; if (quota <= 0) continue;
                var keep = new List<float>();
                for (int q = 0; q < quota; q++) { float target = e.ts[0] + (e.ts[^1] - e.ts[0]) * (quota == 1 ? 0.5f : q / (float)(quota - 1)); float pick = e.ts.OrderBy(t => MathF.Abs(t - target)).First(); if (!keep.Contains(pick) && !keep.Any(k => MathF.Abs(k - pick) * e.len < 0.3f)) keep.Add(pick); }
                keep.Sort(); var oa = V3(verts[oldBoundary[e.edge].a]); var ob = V3(verts[oldBoundary[e.edge].b]);
                splits[e.edge] = keep.Select(t => { var q = oa + (ob - oa) * t; verts.Add(new Vector4(q.X, q.Y, q.Z, 1)); return (t, verts.Count - 1); }).ToList();
            }
        }
        // snap every projection to the nearest available point of its old edge (endpoints or kept split points)
        var proj = new Dictionary<int, (int edge, float t, int pv)>();
        foreach (var (nv, r) in raw)
        {
            var targets = new List<(float t, int v)> { (0f, oldBoundary[r.edge].a), (1f, oldBoundary[r.edge].b) }; if (splits.TryGetValue(r.edge, out var sl)) targets.AddRange(sl);
            var best = targets.OrderBy(x => MathF.Abs(x.t - r.t)).First(); proj[nv] = (r.edge, best.t, best.v);
        }
        var oldSplitByPair = new Dictionary<(int, int), List<int>>(); // (a,b) of old edge -> inner vertices in a->b order
        foreach (var (k, l) in splits) if (l.Count > 0) oldSplitByPair[(oldBoundary[k].a, oldBoundary[k].b)] = l.Select(x => x.v).ToList();        // ordered vertex chain of an old edge after subdivision
        List<int> OldChain(int k) { var e = oldBoundary[k]; var l = new List<int> { e.a }; if (oldSplitByPair.TryGetValue((e.a, e.b), out var inner)) l.AddRange(inner); l.Add(e.b); return l; }
        var zipFaces = new List<List<int>>(); int quads = 0, skipped = 0;
        foreach (var (n1, n2) in newBoundary)
        {
            if (!proj.TryGetValue(n1, out var p1) || !proj.TryGetValue(n2, out var p2)) continue;
            // old side runs opposite: from p2 to p1 along old chains
            List<int> oldPart = null;
            if (p1.edge == p2.edge)
            {
                var ch = OldChain(p1.edge); int i1 = ch.IndexOf(p1.pv), i2 = ch.IndexOf(p2.pv);
                if (i1 >= 0 && i2 >= 0 && i2 <= i1) oldPart = ch.GetRange(i2, i1 - i2 + 1);
            }
            else
            {
                var e1 = oldBoundary[p1.edge]; var e2 = oldBoundary[p2.edge];
                if (e2.b == e1.a) { var c2 = OldChain(p2.edge); var c1 = OldChain(p1.edge); int i2 = c2.IndexOf(p2.pv), i1 = c1.IndexOf(p1.pv); if (i2 >= 0 && i1 >= 0) { oldPart = c2.GetRange(i2, c2.Count - i2); oldPart.AddRange(c1.GetRange(1, i1)); } }
            }
            if (oldPart == null) { skipped++; continue; }
            var poly = new List<int> { n2, n1 }; poly.AddRange(Enumerable.Reverse(oldPart)); // n2 -> n1 -> (old from p1 back to p2, against the old edge direction) -> n2
            poly = poly.Where((v, i) => i == 0 || v != poly[i - 1]).ToList(); if (poly.Count > 2 && poly[^1] == poly[0]) poly.RemoveAt(poly.Count - 1);
            if (poly.Count < 3 || poly.Count > 8) { skipped++; continue; }
            if (StableEdges && poly.Count > 3)
            {
                // old edges are not subdivided: split the strip polygon into a triangle fan from its first vertex
                for (int t3 = 1; t3 + 1 < poly.Count; t3++) { var tri = new List<int> { poly[0], poly[t3], poly[t3 + 1] }; float ta = Area(tri.Select(v => V3(verts[v])).ToList()); if (MathF.Abs(ta) < 1e-3f || MathF.Sign(ta) != W) { skipped++; continue; } zipFaces.Add(tri); quads++; }
                continue;
            }
            var pp = poly.Select(v => V3(verts[v])).ToList(); float ar = Area(pp);
            if (MathF.Abs(ar) < 1e-3f) { skipped++; continue; }
            if (MathF.Sign(ar) != W) { skipped++; continue; } // expected winding by construction; otherwise twisted
            // convexity check
            bool convex = true; for (int i = 0; i < pp.Count; i++) { var A = pp[i]; var B = pp[(i + 1) % pp.Count]; var C = pp[(i + 2) % pp.Count]; float cr = (B.X - A.X) * (C.Z - B.Z) - (B.Z - A.Z) * (C.X - B.X); if (cr * W < -1e-4f) { convex = false; break; } }
            if (!convex) { skipped++; continue; }
            zipFaces.Add(poly); quads++;
        }
        Console.WriteLine($"stitch: old open edges {oldBoundary.Count}, new boundary edges {newBoundary.Count}, projected vertices {proj.Count}, old edges subdivided {splits.Count(x => x.Value.Count > 0)} ({splits.Sum(x => x.Value.Count)} points), strip faces {quads}, skipped {skipped}");
        foreach (var z in zipFaces) { newFaces.Add(z); faceIsCell.Add(false); }
        // ---- 5. assemble faces and edges (regular edges per face, then all user edges of kept faces)
        var faceMap = new int[F.Count]; var outFaces = new List<hkaiNavMesh.Face>(); var outEdges = new List<hkaiNavMesh.Edge>(); var faceData = new List<int>(); var edgeData = new List<int>();
        var oldEdgeNew = new int[E.Count]; Array.Fill(oldEdgeNew, -1); var edgeOld = new List<int>(); var faceOld = new List<int>(); var edgeFace = new List<int>(); var splitFaces = new HashSet<int>();
        hkaiNavMesh.Edge Copy(hkaiNavMesh.Edge ed) => new hkaiNavMesh.Edge { m_a = ed.m_a, m_b = ed.m_b, m_oppositeEdge = ed.m_oppositeEdge, m_oppositeFace = ed.m_oppositeFace, m_flags = ed.m_flags, m_userEdgeCost = ed.m_userEdgeCost };
        if (StableEdges)
        {
            // old edges keep their indices: the whole old edge array is copied as is, new edges are appended after it
            for (int e = 0; e < E.Count; e++) { outEdges.Add(Copy(E[e])); edgeData.Add(nm.m_edgeData[e]); edgeOld.Add(e); edgeFace.Add(-1); oldEdgeNew[e] = e; }
            for (int f = 0; f < F.Count; f++)
            {
                faceMap[f] = f; var fc = F[f];
                outFaces.Add(new hkaiNavMesh.Face { m_startEdgeIndex = fc.m_startEdgeIndex, m_startUserEdgeIndex = fc.m_startUserEdgeIndex, m_numEdges = fc.m_numEdges, m_numUserEdges = fc.m_numUserEdges, m_clusterIndex = fc.m_clusterIndex, m_padding = fc.m_padding });
                faceData.Add(nm.m_faceData[f]); faceOld.Add(f);
                for (int e = 0; e < fc.m_numEdges; e++) edgeFace[fc.m_startEdgeIndex + e] = f;
                for (int u = 0; u < fc.m_numUserEdges; u++) edgeFace[fc.m_startUserEdgeIndex + u] = f;
            }
        }
        else for (int f = 0; f < F.Count; f++)
        {
            faceMap[f] = outFaces.Count; var fc = F[f];
            outFaces.Add(new hkaiNavMesh.Face { m_startEdgeIndex = outEdges.Count, m_startUserEdgeIndex = -1, m_numEdges = fc.m_numEdges, m_numUserEdges = fc.m_numUserEdges, m_clusterIndex = fc.m_clusterIndex, m_padding = fc.m_padding });
            faceData.Add(nm.m_faceData[f]); faceOld.Add(f);
            int added = 0;
            for (int e = 0; e < fc.m_numEdges; e++)
            {
                int oe = fc.m_startEdgeIndex + e; oldEdgeNew[oe] = outEdges.Count;
                if (!removed[f] && oldSplitByPair.TryGetValue((E[oe].m_a, E[oe].m_b), out var inner) && (E[oe].m_oppositeFace == 0xFFFFFFFF || removed[E[oe].m_oppositeFace]))
                {
                    var ch = new List<int> { E[oe].m_a }; ch.AddRange(inner); ch.Add(E[oe].m_b);
                    for (int s2 = 0; s2 + 1 < ch.Count; s2++) { var ne2 = Copy(E[oe]); ne2.m_a = ch[s2]; ne2.m_b = ch[s2 + 1]; ne2.m_oppositeEdge = 0xFFFFFFFF; ne2.m_oppositeFace = 0xFFFFFFFF; outEdges.Add(ne2); edgeData.Add(nm.m_edgeData[oe]); edgeOld.Add(s2 == 0 ? oe : -1); edgeFace.Add(outFaces.Count - 1); }
                    added += ch.Count - 2; splitFaces.Add(outFaces.Count - 1);
                }
                else { outEdges.Add(Copy(E[oe])); edgeData.Add(nm.m_edgeData[oe]); edgeOld.Add(oe); edgeFace.Add(outFaces.Count - 1); }
            }
            outFaces[^1].m_numEdges = (short)(fc.m_numEdges + added);
        }
        int firstNewFace = outFaces.Count;
        var flagOriginal = (hkaiNavMesh.EdgeFlagBits)Enum.Parse(typeof(hkaiNavMesh.EdgeFlagBits), "EDGE_ORIGINAL");
        foreach (var f in newFaces)
        {
            outFaces.Add(new hkaiNavMesh.Face { m_startEdgeIndex = outEdges.Count, m_startUserEdgeIndex = -1, m_numEdges = (short)f.Count, m_numUserEdges = 0, m_clusterIndex = -1, m_padding = 52685 });
            faceData.Add(0); faceOld.Add(-1);
            for (int k = 0; k < f.Count; k++) { outEdges.Add(new hkaiNavMesh.Edge { m_a = f[k], m_b = f[(k + 1) % f.Count], m_oppositeEdge = 0xFFFFFFFF, m_oppositeFace = 0xFFFFFFFF, m_flags = flagOriginal, m_userEdgeCost = 0 }); edgeData.Add(0); edgeOld.Add(-1); edgeFace.Add(outFaces.Count - 1); }
        }
        int userCopied = 0;
        for (int f = 0; f < F.Count && !StableEdges; f++)
        {
            if (F[f].m_numUserEdges == 0) continue; var nf = outFaces[faceMap[f]]; nf.m_startUserEdgeIndex = outEdges.Count;
            for (int u = 0; u < F[f].m_numUserEdges; u++) { int oe = F[f].m_startUserEdgeIndex + u; oldEdgeNew[oe] = outEdges.Count; outEdges.Add(Copy(E[oe])); edgeData.Add(nm.m_edgeData[oe]); edgeOld.Add(oe); edgeFace.Add(faceMap[f]); userCopied++; }
        }
        // remap old opposites
        var changedOld = new HashSet<int>(splitFaces); int lostUser = 0;
        for (int k = 0; k < outEdges.Count; k++)
        {
            var ed = outEdges[k]; if (edgeOld[k] < 0 || ed.m_oppositeFace == 0xFFFFFFFF) continue;
            int nf2 = faceMap[ed.m_oppositeFace]; int ne = ed.m_oppositeEdge < oldEdgeNew.Length ? oldEdgeNew[ed.m_oppositeEdge] : -1;
            if (edgeFace[k] < 0) continue;
            if (removed[ed.m_oppositeFace] || removed[edgeFace[k]]) nf2 = -1;
            if (nf2 < 0 || ne < 0) { if (k >= firstNewFace && edgeFace[k] < firstNewFace && outFaces[edgeFace[k]].m_startUserEdgeIndex >= 0 && k >= outFaces[edgeFace[k]].m_startUserEdgeIndex) lostUser++; ed.m_oppositeFace = 0xFFFFFFFF; ed.m_oppositeEdge = 0xFFFFFFFF; changedOld.Add(edgeFace[k]); }
            else { ed.m_oppositeFace = (uint)nf2; ed.m_oppositeEdge = (uint)ne; }
        }
        // link every open edge of a new face to the reversed open regular edge of any face
        var open = new Dictionary<(int, int), int>();
        for (int f = 0; f < outFaces.Count; f++) for (int k = outFaces[f].m_startEdgeIndex; k < outFaces[f].m_startEdgeIndex + outFaces[f].m_numEdges; k++) if (outEdges[k].m_oppositeFace == 0xFFFFFFFF) open.TryAdd((outEdges[k].m_a, outEdges[k].m_b), k);
        int links = 0;
        for (int f = firstNewFace; f < outFaces.Count; f++)
            for (int k = outFaces[f].m_startEdgeIndex; k < outFaces[f].m_startEdgeIndex + outFaces[f].m_numEdges; k++)
            {
                var ed = outEdges[k]; if (ed.m_oppositeFace != 0xFFFFFFFF) continue;
                if (!open.TryGetValue((ed.m_b, ed.m_a), out var o) || outEdges[o].m_oppositeFace != 0xFFFFFFFF) continue;
                int of = edgeFace[o]; if (of == f) continue;
                ed.m_oppositeEdge = (uint)o; ed.m_oppositeFace = (uint)of; outEdges[o].m_oppositeEdge = (uint)k; outEdges[o].m_oppositeFace = (uint)f; links++;
                if (of < firstNewFace) changedOld.Add(of);
            }
        int newOpen = 0, linkedToOld = 0;
        for (int f = firstNewFace; f < outFaces.Count; f++) for (int k = outFaces[f].m_startEdgeIndex; k < outFaces[f].m_startEdgeIndex + outFaces[f].m_numEdges; k++) { if (outEdges[k].m_oppositeFace == 0xFFFFFFFF) newOpen++; else if (outEdges[k].m_oppositeFace < firstNewFace) linkedToOld++; }
        Console.WriteLine($"faces {F.Count} -> {outFaces.Count} (removed {removed.Count(r => r)}, new cells {faceIsCell.Count(c => c)}, zipper {faceIsCell.Count(c => !c)}); edges {E.Count} -> {outEdges.Count} (user edges kept {userCopied}); links {links}; old faces touched {changedOld.Count}; new open edges {newOpen}; new-to-old connections {linkedToOld}");
        if (Environment.GetEnvironmentVariable("REGEN_STRIPDBG") != null)
        {
            var allEdges = new Dictionary<(int, int), int>(); for (int k = 0; k < outEdges.Count; k++) allEdges.TryAdd((outEdges[k].m_a, outEdges[k].m_b), k);
            int shown = 0;
            for (int f = firstNewFace; f < outFaces.Count && shown < 4; f++)
            {
                if (faceIsCell[f - firstNewFace]) continue; shown++;
                var fc = outFaces[f]; Console.WriteLine($"strip face {f}:");
                for (int k = fc.m_startEdgeIndex; k < fc.m_startEdgeIndex + fc.m_numEdges; k++) { var ed = outEdges[k]; bool rev = allEdges.TryGetValue((ed.m_b, ed.m_a), out var r); Console.WriteLine($"   {ed.m_a}{(ed.m_a < oldVertCount ? "o" : "")}->{ed.m_b}{(ed.m_b < oldVertCount ? "o" : "")} opp {(ed.m_oppositeFace == 0xFFFFFFFF ? "-" : ed.m_oppositeFace.ToString())}; reverse exists {rev}{(rev ? $" in face {edgeFace[r]} (opp {(outEdges[r].m_oppositeFace == 0xFFFFFFFF ? "-" : outEdges[r].m_oppositeFace.ToString())})" : "")}"); }
            }
            foreach (var (k, l) in splits.Take(3)) { var e = oldBoundary[k]; Console.WriteLine($"old edge {e.a}->{e.b} face {e.face} split at {string.Join(",", l.Select(x => x.v))}; out face {faceMap[e.face]} edges: " + string.Join(" ", Enumerable.Range(outFaces[faceMap[e.face]].m_startEdgeIndex, outFaces[faceMap[e.face]].m_numEdges).Select(q => $"{outEdges[q].m_a}->{outEdges[q].m_b}"))); }
        }
        // connectivity: new faces reachable from old faces
        var reach = new bool[outFaces.Count]; var bq = new Queue<int>(); for (int f = 0; f < firstNewFace; f++) { reach[f] = !removed[f]; }
        for (int f = firstNewFace; f < outFaces.Count; f++) for (int k = outFaces[f].m_startEdgeIndex; k < outFaces[f].m_startEdgeIndex + outFaces[f].m_numEdges; k++) if (outEdges[k].m_oppositeFace != 0xFFFFFFFF && outEdges[k].m_oppositeFace < firstNewFace && !reach[f]) { reach[f] = true; bq.Enqueue(f); }
        while (bq.Count > 0) { int f = bq.Dequeue(); for (int k = outFaces[f].m_startEdgeIndex; k < outFaces[f].m_startEdgeIndex + outFaces[f].m_numEdges; k++) { var of = outEdges[k].m_oppositeFace; if (of != 0xFFFFFFFF && !reach[of]) { reach[of] = true; bq.Enqueue((int)of); } } }
        Console.WriteLine($"new faces connected to the old navmesh: {Enumerable.Range(firstNewFace, outFaces.Count - firstNewFace).Count(f => reach[f])} of {outFaces.Count - firstNewFace}");
        if (dropCells == null)
        {
            // report every grid component: size, bounds, whether it reached the old navmesh
            foreach (var g in Enumerable.Range(0, cellList.Count).GroupBy(ci2 => cellList[ci2].c).Where(g => g.Count() >= int.Parse(Environment.GetEnvironmentVariable("REGEN_LISTMIN") ?? "30")).OrderByDescending(g => g.Count()))
            {
                var cl = g.Select(ci2 => cellList[ci2]).ToList(); bool conn = g.Any(ci2 => reach[firstNewFace + ci2]);
                Console.WriteLine($"   component {g.Key}: {cl.Count} cells ({cl.Count * CS * CS:0} m2), x {X0 + cl.Min(q => q.i) * CS:0.#}..{X0 + (cl.Max(q => q.i) + 1) * CS:0.#}, z {Z0 + cl.Min(q => q.j) * CS:0.#}..{Z0 + (cl.Max(q => q.j) + 1) * CS:0.#}, y {cl.Min(q => q.y):0.#}..{cl.Max(q => q.y):0.#}, connected to old navmesh: {conn}");
            }
        }
        if (dropCells == null && Environment.GetEnvironmentVariable("REGEN_KEEPALL") == null)
        {
            dropCells = new HashSet<(int, int, int)>();
            var bigOrConnected = Enumerable.Range(0, cellList.Count).GroupBy(ci2 => cellList[ci2].c).Where(g => g.Count() >= int.Parse(Environment.GetEnvironmentVariable("REGEN_MINCELLS") ?? "60") || g.Any(ci2 => reach[firstNewFace + ci2])).Select(g => g.Key).ToHashSet();
            for (int ci2 = 0; ci2 < cellList.Count; ci2++) if (!bigOrConnected.Contains(cellList[ci2].c)) dropCells.Add((cellList[ci2].i, cellList[ci2].j, (int)MathF.Round(cellList[ci2].y * 10)));
            if (dropCells.Count > 0) { Console.WriteLine($"--- {dropCells.Count} cells are in small components not connected to the old navmesh; second pass without them"); Run(objs, nm, args, ser); return; }
        }

        if (Environment.GetEnvironmentVariable("REGEN_PATH") is string rp)
        {
            int FaceAt(float x, float y, float z) { for (int f = 0; f < outFaces.Count; f++) { if (f < firstNewFace && removed[f]) continue; var p = Enumerable.Range(0, outFaces[f].m_numEdges).Select(k => V3(verts[outEdges[outFaces[f].m_startEdgeIndex + k].m_a])).ToList(); if (p.Max(v => v.X) < x || p.Min(v => v.X) > x || p.Max(v => v.Z) < z || p.Min(v => v.Z) > z) continue; bool inside = false; for (int i = 0, j = p.Count - 1; i < p.Count; j = i++) if ((p[i].Z > z) != (p[j].Z > z) && x < (p[j].X - p[i].X) * (z - p[i].Z) / (p[j].Z - p[i].Z) + p[i].X) inside = !inside; if (inside && MathF.Abs(p.Average(v => v.Y) - y) < 1.2f) return f; } return -1; }
            var pts = rp.Split(';').Select(t => t.Split(',').Select(v => float.Parse(v, inv)).ToArray()).ToList(); var fids = pts.Select(p => FaceAt(p[0], p[1], p[2])).ToList();
            var compOf = new int[outFaces.Count]; Array.Fill(compOf, -1); int cid = 0;
            for (int s0 = 0; s0 < outFaces.Count; s0++) { if (compOf[s0] >= 0) continue; var qq = new Queue<int>(); qq.Enqueue(s0); compOf[s0] = cid; while (qq.Count > 0) { int f = qq.Dequeue(); var fc = outFaces[f]; var idx = Enumerable.Range(fc.m_startEdgeIndex, fc.m_numEdges).ToList(); if (fc.m_numUserEdges > 0) idx.AddRange(Enumerable.Range(fc.m_startUserEdgeIndex, fc.m_numUserEdges)); foreach (var k in idx) { var of = outEdges[k].m_oppositeFace; if (of != 0xFFFFFFFF && of < outFaces.Count && compOf[of] < 0) { compOf[of] = cid; qq.Enqueue((int)of); } } } cid++; }
            for (int k = 0; k < pts.Count; k++) Console.WriteLine($"   point ({pts[k][0]},{pts[k][1]},{pts[k][2]}): face {fids[k]} {(fids[k] >= firstNewFace ? "new" : fids[k] >= 0 ? "old" : "-")}, component {(fids[k] >= 0 ? compOf[fids[k]] : -1)} size {(fids[k] >= 0 ? compOf.Count(x => x == compOf[fids[k]]) : 0)}");
        }
        // debug image: old faces blue (by height), removed red, new connected green, new disconnected magenta, zipper yellow
        if (Environment.GetEnvironmentVariable("REGEN_PNG") is string png)
        {
            float pcs = 0.1f; float bx0 = X0 - 2, bz0 = Z0 - 2, bx1 = X1 + 2, bz1 = Z1 + 2; if (Environment.GetEnvironmentVariable("REGEN_BOX") is string bb) { var q = bb.Split(",").Select(v => float.Parse(v, inv)).ToArray(); bx0 = q[0]; bz0 = q[1]; bx1 = q[2]; bz1 = q[3]; pcs = q[4]; }
            int PW = (int)((bx1 - bx0) / pcs), PH = (int)((bz1 - bz0) / pcs); var rgb = new byte[PW * PH * 3];
            void Fill(List<Vector3> poly, byte r, byte g, byte b)
            {
                var mn = poly.Aggregate(Vector3.Min); var mx = poly.Aggregate(Vector3.Max);
                for (int px = Math.Max(0, (int)((mn.X - bx0) / pcs)); px <= Math.Min(PW - 1, (int)((mx.X - bx0) / pcs)); px++)
                    for (int pz = Math.Max(0, (int)((mn.Z - bz0) / pcs)); pz <= Math.Min(PH - 1, (int)((mx.Z - bz0) / pcs)); pz++)
                    {
                        float x = bx0 + (px + .5f) * pcs, z = bz0 + (pz + .5f) * pcs; bool inside = false;
                        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++) if ((poly[i].Z > z) != (poly[j].Z > z) && x < (poly[j].X - poly[i].X) * (z - poly[i].Z) / (poly[j].Z - poly[i].Z) + poly[i].X) inside = !inside;
                        if (!inside) continue; int o = ((PH - 1 - pz) * PW + px) * 3; rgb[o] = r; rgb[o + 1] = g; rgb[o + 2] = b;
                    }
            }
            var band = (Environment.GetEnvironmentVariable("REGEN_YBAND") ?? "-1e9,1e9").Split(",").Select(v => float.Parse(v, inv)).ToArray();
            for (int f = 0; f < F.Count; f++) { var p = oldFaces[f].Verts.Select(i => V3(V[i])).ToList(); if (oldFaces[f].C.Y < band[0] || oldFaces[f].C.Y > band[1]) continue; if (oldFaces[f].Max.X < X0 - 2 || oldFaces[f].Min.X > X1 + 2 || oldFaces[f].Max.Z < Z0 - 2 || oldFaces[f].Min.Z > Z1 + 2 || oldFaces[f].C.Y < YLO || oldFaces[f].C.Y > YHI) continue; if (removed[f]) Fill(p, 255, 0, 0); else { byte b = (byte)Math.Clamp(80 + (oldFaces[f].C.Y - 20) * 8, 80, 255); Fill(p, (byte)(b / 4), (byte)(b / 4), b); } }
            for (int f = firstNewFace; f < outFaces.Count; f++) { var p = Enumerable.Range(0, outFaces[f].m_numEdges).Select(k => V3(verts[outEdges[outFaces[f].m_startEdgeIndex + k].m_a])).ToList(); if (p.Average(q => q.Y) < band[0] || p.Average(q => q.Y) > band[1]) continue; bool zip = !faceIsCell[f - firstNewFace]; if (zip) Fill(p, 255, 255, 0); else if (reach[f]) Fill(p, 0, 220, 0); else Fill(p, 220, 0, 220); }
            if (Environment.GetEnvironmentVariable("REGEN_RAW") != null)
            {
                // raw walkable cells (before erosion), coloured by height: blue (low) -> green -> red (high); old nav outline stays
                Array.Clear(rgb); float lo = float.Parse(Environment.GetEnvironmentVariable("REGEN_RAW").Split(",")[0], inv), hi = float.Parse(Environment.GetEnvironmentVariable("REGEN_RAW").Split(",")[1], inv);
                foreach (var of in oldFaces) { if (removed[of.Index] || of.C.Y < lo || of.C.Y > hi || of.Max.X < bx0 || of.Min.X > bx1 || of.Max.Z < bz0 || of.Min.Z > bz1) continue; Fill(of.Verts.Select(i => V3(V[i])).ToList(), 70, 70, 70); }
                foreach (var kv in rawCells) foreach (var y in kv.Value) { if (y < lo || y > hi) continue; float t = (y - lo) / (hi - lo); byte r = (byte)(255 * Math.Clamp(2 * t - 1, 0, 1)), g = (byte)(255 * (1 - MathF.Abs(2 * t - 1))), b = (byte)(255 * Math.Clamp(1 - 2 * t, 0, 1)); var (ci3, cj3) = kv.Key; Fill(new List<Vector3> { new(X0 + ci3 * CS, y, Z0 + cj3 * CS), new(X0 + (ci3 + 1) * CS, y, Z0 + cj3 * CS), new(X0 + (ci3 + 1) * CS, y, Z0 + (cj3 + 1) * CS), new(X0 + ci3 * CS, y, Z0 + (cj3 + 1) * CS) }, r, g, b); }
                Geo.Png(png, PW, PH, rgb); Console.WriteLine("raw cell image written"); return;
            }
            void Line(Vector3 a, Vector3 b, byte r, byte g, byte bl) { for (float t = 0; t <= 1; t += 0.01f) { float x = a.X + (b.X - a.X) * t, z = a.Z + (b.Z - a.Z) * t; int px = (int)((x - bx0) / pcs), pz = (int)((z - bz0) / pcs); if (px < 0 || pz < 0 || px >= PW || pz >= PH) continue; int o = ((PH - 1 - pz) * PW + px) * 3; rgb[o] = r; rgb[o + 1] = g; rgb[o + 2] = bl; } }
            foreach (var (ea, eb, _) in oldBoundary) if (verts[ea].Y >= band[0] && verts[ea].Y <= band[1]) Line(V3(verts[ea]), V3(verts[eb]), 255, 255, 255);
            foreach (var ((ei, ej), ey) in eroded) { if (ey < band[0] || ey > band[1]) continue; var p = new List<Vector3> { new(X0 + ei * CS + .15f, ey, Z0 + ej * CS + .15f), new(X0 + ei * CS + .35f, ey, Z0 + ej * CS + .15f), new(X0 + ei * CS + .35f, ey, Z0 + ej * CS + .35f), new(X0 + ei * CS + .15f, ey, Z0 + ej * CS + .35f) }; Fill(p, 0, 100, 60); }
            Geo.Png(png, PW, PH, rgb);
        }
        // ---- 6. clearance caches
        var boundaryVert = new HashSet<int>(); foreach (var ed in outEdges) if (ed.m_oppositeFace == 0xFFFFFFFF) { boundaryVert.Add(ed.m_a); boundaryVert.Add(ed.m_b); }
        foreach (var cache in objs.OfType<hkaiNavMeshClearanceCache>())
        {
            var oldOff = cache.m_faceOffsets; var oldPairs = cache.m_edgePairClearances; var offs = new List<uint>(); var pairs = new List<byte>();
            for (int f = 0; f < outFaces.Count; f++)
            {
                offs.Add((uint)pairs.Count); int of = faceOld[f];
                int kNow = outFaces[f].m_numUserEdges; for (int k = outFaces[f].m_startEdgeIndex; k < outFaces[f].m_startEdgeIndex + outFaces[f].m_numEdges; k++) if (outEdges[k].m_oppositeFace != 0xFFFFFFFF) kNow++;
                int stOld = of >= 0 ? (int)oldOff[of] : 0, enOld = of >= 0 ? (of + 1 < oldOff.Count ? (int)oldOff[of + 1] : oldPairs.Count) : 0;
                if (of >= 0 && !changedOld.Contains(f) && enOld - stOld == 1 + kNow * (kNow - 1) / 2) { for (int k = stOld; k < enOld; k++) pairs.Add(oldPairs[k]); }
                else { int n = outFaces[f].m_numUserEdges; for (int k = outFaces[f].m_startEdgeIndex; k < outFaces[f].m_startEdgeIndex + outFaces[f].m_numEdges; k++) if (outEdges[k].m_oppositeFace != 0xFFFFFFFF) n++; for (int k = 0; k < n * (n - 1) / 2; k++) pairs.Add(254); pairs.Add(255); /* block = pair values + 0xFF terminator */ }
            }
            var mcp = new List<hkaiNavMeshClearanceCache.McpDataInteger>();
            for (int k = 0; k < outEdges.Count; k++)
            {
                int oe = edgeOld[k];
                if (oe >= 0 && !changedOld.Contains(edgeFace[k])) mcp.Add(new hkaiNavMeshClearanceCache.McpDataInteger { m_interpolant = cache.m_mcpData[oe].m_interpolant, m_clearance = cache.m_mcpData[oe].m_clearance });
                else mcp.Add(new hkaiNavMeshClearanceCache.McpDataInteger { m_interpolant = 0, m_clearance = (byte)(outEdges[k].m_oppositeFace == 0xFFFFFFFF ? 0 : 254) });
            }
            var vc = new List<byte>(); for (int k = 0; k < verts.Count; k++) vc.Add(k < oldVertCount ? cache.m_vertexClearances[k] : (byte)255);
            Set(cache.m_faceOffsets, offs); Set(cache.m_edgePairClearances, pairs); Set(cache.m_mcpData, mcp); Set(cache.m_vertexClearances, vc); cache.m_uncalculatedFacesLowerBound = outFaces.Count; cache.m_unusedEdgePairElements = 0;
        }

        Set(nm.m_faces, outFaces); Set(nm.m_edges, outEdges); Set(nm.m_vertices, verts); Set(nm.m_faceData, faceData); Set(nm.m_edgeData, edgeData);

        Console.WriteLine($"max edges per face: old part {outFaces.Take(firstNewFace).Max(x => x.m_numEdges)}, new part {outFaces.Skip(firstNewFace).Max(x => x.m_numEdges)}; clearance pairs {objs.OfType<hkaiNavMeshClearanceCache>().First().m_edgePairClearances.Count}");
        // ---- 7. rebuild static AABB tree
        var impl = objs.OfType<hkcdStaticAabbTree.Impl>().Single(); var tree = impl.m_tree;
        // the tree domain (and the mesh aabb) must contain the new faces
        { var allP = Enumerable.Range(firstNewFace, outFaces.Count - firstNewFace).SelectMany(f => Enumerable.Range(outFaces[f].m_startEdgeIndex, outFaces[f].m_numEdges)).Select(k => V3(verts[outEdges[k].m_a])).ToList();
          if (allP.Count > 0) { var nmn = allP.Aggregate(Vector3.Min) - new Vector3(0.5f); var nmx = allP.Aggregate(Vector3.Max) + new Vector3(0.5f);
            var d0 = tree.m_domain.m_min; var d1 = tree.m_domain.m_max; var e0 = Vector3.Min(V3(d0), nmn); var e1 = Vector3.Max(V3(d1), nmx);
            if (e0 != V3(d0) || e1 != V3(d1)) { tree.m_domain.m_min = new Vector4(e0, d0.W); tree.m_domain.m_max = new Vector4(e1, d1.W); Console.WriteLine($"tree domain expanded to {e0} .. {e1}"); }
            var a0 = nm.m_aabb.m_min; var a1 = nm.m_aabb.m_max; var f0 = Vector3.Min(V3(a0), nmn); var f1 = Vector3.Max(V3(a1), nmx);
            if (f0 != V3(a0) || f1 != V3(a1)) { nm.m_aabb.m_min = new Vector4(f0, a0.W); nm.m_aabb.m_max = new Vector4(f1, a1.W); Console.WriteLine($"mesh aabb expanded to {f0} .. {f1}"); } } }
        var dmin = V3(tree.m_domain.m_min); var dmax = V3(tree.m_domain.m_max);
        var fmin = new Vector3[outFaces.Count]; var fmax = new Vector3[outFaces.Count];
        for (int f = 0; f < outFaces.Count; f++) { var mn = new Vector3(float.MaxValue); var mx = new Vector3(float.MinValue); for (int k = 0; k < outFaces[f].m_numEdges; k++) { var p = V3(verts[outEdges[outFaces[f].m_startEdgeIndex + k].m_a]); mn = Vector3.Min(mn, p); mx = Vector3.Max(mx, p); } fmin[f] = mn; fmax[f] = mx; if (Vector3.Min(mn, dmin) != dmin || Vector3.Max(mx, dmax) != dmax) throw new Exception($"face {f} outside tree domain"); }
        var nodes = new List<Aabb6BytesCodec>();
        (byte[] xyz, Vector3 mn, Vector3 mx) Enc(Vector3 pmn, Vector3 pmx, Vector3 bmn, Vector3 bmx)
        {
            var xyz = new byte[3]; var omn = pmn; var omx = pmx;
            for (int a = 0; a < 3; a++)
            {
                float ext = pmx[a] - pmn[a]; int lo = 0, hi = 0;
                if (ext > 0) { lo = Math.Clamp((int)MathF.Floor(MathF.Sqrt(MathF.Max(0, (bmn[a] - pmn[a]) / ext) * 226)), 0, 15); hi = Math.Clamp((int)MathF.Floor(MathF.Sqrt(MathF.Max(0, (pmx[a] - bmx[a]) / ext) * 226)), 0, 15); }
                while (lo > 0 && pmn[a] + lo * lo / 226f * ext > bmn[a]) lo--; while (hi > 0 && pmx[a] - hi * hi / 226f * ext < bmx[a]) hi--;
                xyz[a] = (byte)((lo << 4) | hi); float nmn = pmn[a] + lo * lo / 226f * ext, nmx = pmx[a] - hi * hi / 226f * ext;
                if (a == 0) { omn.X = nmn; omx.X = nmx; } else if (a == 1) { omn.Y = nmn; omx.Y = nmx; } else { omn.Z = nmn; omx.Z = nmx; }
            }
            return (xyz, omn, omx);
        }
        void Build(List<int> fs, Vector3 pmn, Vector3 pmx)
        {
            var bmn = fs.Select(f => fmin[f]).Aggregate(Vector3.Min); var bmx = fs.Select(f => fmax[f]).Aggregate(Vector3.Max);
            var (xyz, dmn, dmx) = nodes.Count == 0 ? (new byte[3], pmn, pmx) : Enc(pmn, pmx, bmn, bmx);
            if (fs.Count == 1) { int d = fs[0]; var lf = new Aabb6BytesCodec { m_hiData = (byte)((d >> 16) & 0x7F), m_loData = (ushort)(d & 0xFFFF) }; Array.Copy(xyz, lf.m_xyz, 3); nodes.Add(lf); return; }
            var ext = bmx - bmn; int axis = ext.X >= ext.Y && ext.X >= ext.Z ? 0 : ext.Y >= ext.Z ? 1 : 2;
            var sorted = fs.OrderBy(f => (fmin[f][axis] + fmax[f][axis]) / 2).ToList(); int half = sorted.Count / 2;
            var node = new Aabb6BytesCodec { m_hiData = (byte)(0x80 | ((half >> 16) & 0x7F)), m_loData = (ushort)(half & 0xFFFF) }; Array.Copy(xyz, node.m_xyz, 3); nodes.Add(node);
            Build(sorted.Take(half).ToList(), dmn, dmx); Build(sorted.Skip(half).ToList(), dmn, dmx);
        }
        var liveFaces = Enumerable.Range(0, outFaces.Count).Where(f => f >= firstNewFace || !removed[f]).ToList();
        Build(liveFaces, dmin, dmax);
        Set(tree.m_nodes, nodes);
        // validate the tree
        int leaves = 0, okLeaves = 0; var seenFace = new bool[outFaces.Count];
        void Walk(int i, Vector3 pmn, Vector3 pmx)
        {
            var nd = nodes[i]; var ext = pmx - pmn; var mn = pmn; var mx = pmx;
            for (int a = 0; a < 3; a++) { int lo = nd.m_xyz[a] >> 4, hi = nd.m_xyz[a] & 15; float l = lo * lo / 226f * ext[a], h = hi * hi / 226f * ext[a]; if (a == 0) { mn.X += l; mx.X -= h; } else if (a == 1) { mn.Y += l; mx.Y -= h; } else { mn.Z += l; mx.Z -= h; } }
            int data = ((nd.m_hiData & 0x7F) << 16) | nd.m_loData;
            if ((nd.m_hiData & 0x80) == 0) { leaves++; seenFace[data] = true; const float t = 1e-3f; if (fmin[data].X >= mn.X - t && fmin[data].Y >= mn.Y - t && fmin[data].Z >= mn.Z - t && fmax[data].X <= mx.X + t && fmax[data].Y <= mx.Y + t && fmax[data].Z <= mx.Z + t) okLeaves++; return; }
            Walk(i + 1, mn, mx); Walk(i + 2 * data, mn, mx);
        }
        Walk(0, dmin, dmax);
        Console.WriteLine($"tree: nodes {nodes.Count}, leaves {leaves}, containing {okLeaves}, all live faces present {liveFaces.All(f => seenFace[f])}, dead faces in tree {Enumerable.Range(0, firstNewFace).Count(f => removed[f] && seenFace[f])}");

        // ---- 8. consistency checks
        int bad = 0;
        for (int k = 0; k < outEdges.Count; k++) { var ed = outEdges[k]; if (ed.m_oppositeFace == 0xFFFFFFFF) continue; if (ed.m_oppositeEdge >= outEdges.Count) { bad++; continue; } var o = outEdges[(int)ed.m_oppositeEdge]; if (o.m_oppositeEdge != k || edgeFace[(int)ed.m_oppositeEdge] != ed.m_oppositeFace) bad++; if (edgeFace[k] >= firstNewFace && (o.m_a != ed.m_b || o.m_b != ed.m_a)) bad++; }
        Console.WriteLine($"edge symmetry errors: {bad}");
        if (bad > 0) throw new Exception("inconsistent edges");

        if (args[2] != "-") using (var o = File.Create(args[2])) ser.Write(objs[0], o);
        Console.WriteLine(args[2] == "-" ? "dry run, nothing written" : $"written {args[2]}");
    }

    static void Set<T>(List<T> dst, List<T> src) { var copy = src.ToList(); dst.Clear(); dst.AddRange(copy); }
    static int FaceOfEdge(List<hkaiNavMesh.Face> faces, int edge)
    {
        int lo = 0, hi = faces.Count - 1;
        while (lo < hi) { int mid = (lo + hi + 1) / 2; if (faces[mid].m_startEdgeIndex <= edge) lo = mid; else hi = mid - 1; }
        return lo;
    }
}






























