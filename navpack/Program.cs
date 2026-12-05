using SoulsFormats;

// navpack bnd <orig.nvmhktbnd.dcx> <out.dcx> <entryName>=<file>... : replace entries, rewrap Kraken; first verifies untouched round-trip is byte-identical
// navpack raw <orig.dcx> <raw> <out.dcx> : rewrap raw data with the original's header; verifies round-trip of the original first
static byte[] Pad(byte[] wrapped, byte[] orig) => wrapped; // Krak pads to 16
static byte[] Wrap(byte[] origDcx, byte[] raw)
{
    foreach (int dll in new[] { 6, 8 })
    {
        var rt = Krak.Wrap(origDcx, DCX.Decompress(origDcx).ToArray(), dll);
        if (rt.AsSpan().SequenceEqual(origDcx)) { Console.WriteLine($"round-trip of original byte-identical with oodle {dll}"); return Krak.Wrap(origDcx, raw, dll); }
        // allow original without trailing pad
        if (rt.Length >= origDcx.Length && rt.AsSpan(0, origDcx.Length).SequenceEqual(origDcx)) { Console.WriteLine($"round-trip identical except padding (oodle {dll})"); var w = Krak.Wrap(origDcx, raw, dll); return w; }
        Console.WriteLine($"oodle {dll}: round-trip differs (len {rt.Length} vs {origDcx.Length})");
    }
    throw new Exception("no byte-identical round-trip; refusing to write");
}

if (args[0] == "bnd")
{
    var orig = File.ReadAllBytes(args[1]);
    var raw = DCX.Decompress(orig).ToArray();
    var b = BND4.Read(raw);
    // untouched BND re-serialization must reproduce the raw bytes
    var rew = b.Write(DCX.Type.None);
    if (!rew.AsSpan().SequenceEqual(raw)) throw new Exception($"BND4 rewrite not identical ({rew.Length} vs {raw.Length})");
    Console.WriteLine("BND4 untouched rewrite identical");
    foreach (var kv in args.Skip(3).Select(x => x.Split('=', 2)))
    {
        var f = b.Files.Where(x => Path.GetFileName(x.Name.Replace('\\', '/')).Equals(kv[0], StringComparison.OrdinalIgnoreCase)).ToList();
        if (f.Count != 1) throw new Exception($"{kv[0]}: {f.Count} matches");
        f[0].Bytes = File.ReadAllBytes(kv[1]); Console.WriteLine($"{f[0].ID} {f[0].Name} <- {kv[1]} ({f[0].Bytes.Length} bytes)");
    }
    var nraw = b.Write(DCX.Type.None);
    var outb = Wrap(orig, nraw);
    // verify decode
    var chk = BND4.Read(DCX.Decompress(outb).ToArray());
    foreach (var kv in args.Skip(3).Select(x => x.Split('=', 2)))
    {
        var f = chk.Files.First(x => Path.GetFileName(x.Name.Replace('\\', '/')).Equals(kv[0], StringComparison.OrdinalIgnoreCase));
        if (!f.Bytes.Span.SequenceEqual(File.ReadAllBytes(kv[1]))) throw new Exception("verify failed " + kv[0]);
    }
    int same = 0; var ob = BND4.Read(raw); for (int i = 0; i < ob.Files.Count; i++) if (ob.Files[i].Bytes.Span.SequenceEqual(chk.Files[i].Bytes.Span)) same++;
    Console.WriteLine($"verified: {chk.Files.Count} entries, unchanged {same}");
    File.WriteAllBytes(args[2], outb); Console.WriteLine($"written {args[2]} ({outb.Length} bytes, orig {orig.Length})");
    return;
}
if (args[0] == "raw")
{
    var orig = File.ReadAllBytes(args[1]); var raw = File.ReadAllBytes(args[2]);
    var outb = Wrap(orig, raw);
    if (!DCX.Decompress(outb).ToArray().AsSpan().SequenceEqual(raw)) throw new Exception("verify failed");
    File.WriteAllBytes(args[3], outb); Console.WriteLine($"written {args[3]} ({outb.Length} bytes, orig {orig.Length})");
    return;
}
