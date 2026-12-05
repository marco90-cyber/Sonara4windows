using System.Buffers.Binary;
using System.Text;

namespace Sonara.Core.Audio;

/// <summary>
/// Trasforma un MP4 audio «frammentato» (moof + mdat a pezzi, come quelli di YouTube) in un M4A normale
/// con un solo indice dei campioni. L'audio non viene ricodificato. Serve dove Windows non legge i frammenti.
/// </summary>
public static class Mp4Defrag
{
    private readonly record struct Box(string Type, int Start, int Body, int End);

    private const int SamplesPerChunk = 50;

    private static List<Box> Boxes(byte[] d, int from, int to)
    {
        var list = new List<Box>();
        var p = from;
        while (p + 8 <= to)
        {
            long size = U32(d, p);
            var header = 8;
            if (size == 1 && p + 16 <= to) { size = (long)BinaryPrimitives.ReadUInt64BigEndian(d.AsSpan(p + 8)); header = 16; }
            else if (size == 0) size = to - p;
            if (size < header || p + size > to) break;
            list.Add(new Box(Encoding.ASCII.GetString(d, p + 4, 4), p, p + header, (int)(p + size)));
            p += (int)size;
        }
        return list;
    }

    private static uint U32(byte[] d, int p) => BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(p));

    private static Box Child(byte[] d, Box parent, string type) =>
        Boxes(d, parent.Body, parent.End).FirstOrDefault(b => b.Type == type) is { Type: not null } b
            ? b : throw new InvalidDataException($"MP4 senza «{type}»");

    private static byte[] Raw(byte[] d, Box b) => d[b.Start..b.End];

    private static byte[] Make(string type, params byte[][] parts)
    {
        var len = 8 + parts.Sum(x => x.Length);
        var r = new byte[len];
        BinaryPrimitives.WriteUInt32BigEndian(r, (uint)len);
        Encoding.ASCII.GetBytes(type, r.AsSpan(4));
        var p = 8;
        foreach (var x in parts) { x.CopyTo(r, p); p += x.Length; }
        return r;
    }

    private static byte[] Words(params uint[] v)
    {
        var r = new byte[v.Length * 4];
        for (var i = 0; i < v.Length; i++) BinaryPrimitives.WriteUInt32BigEndian(r.AsSpan(i * 4), v[i]);
        return r;
    }

    /// <summary>Copia di mvhd, mdhd o tkhd con la durata scritta dentro.</summary>
    private static byte[] WithDuration(byte[] d, Box b, ulong duration)
    {
        var r = Raw(d, b);
        var body = b.Body - b.Start;
        var v1 = r[body] == 1;
        var at = body + (b.Type == "tkhd" ? (v1 ? 28 : 20) : (v1 ? 24 : 16));
        if (v1) BinaryPrimitives.WriteUInt64BigEndian(r.AsSpan(at), duration);
        else BinaryPrimitives.WriteUInt32BigEndian(r.AsSpan(at), (uint)Math.Min(duration, uint.MaxValue));
        return r;
    }

    private static uint Timescale(byte[] d, Box b) => U32(d, b.Body + (d[b.Body] == 1 ? 20 : 12));

    /// <summary>I primi blocchi del file, per il log.</summary>
    public static string Describe(string path)
    {
        var d = File.ReadAllBytes(path);
        var top = Boxes(d, 0, d.Length);
        return $"{string.Join(" ", top.Take(8).Select(b => b.Type))} (blocchi: {top.Count}, frammenti: {top.Count(b => b.Type == "moof")}, {d.Length} byte)";
    }

    /// <summary>Scrive in <paramref name="target"/> la versione normale di <paramref name="source"/>; false se non è frammentato.</summary>
    public static bool Convert(string source, string target)
    {
        var result = Convert(File.ReadAllBytes(source));
        if (result == null) return false;
        File.WriteAllBytes(target, result);
        return true;
    }

    public static byte[]? Convert(byte[] d)
    {
        var top = Boxes(d, 0, d.Length);
        if (!top.Any(b => b.Type == "moof")) return null;
        var moov = top.FirstOrDefault(b => b.Type == "moov");
        if (moov.Type == null) throw new InvalidDataException("MP4 senza «moov»");
        var mvhd = Child(d, moov, "mvhd");
        var trak = Child(d, moov, "trak");
        var tkhd = Child(d, trak, "tkhd");
        var trackId = U32(d, tkhd.Body + (d[tkhd.Body] == 1 ? 20 : 12));
        var mdia = Child(d, trak, "mdia");
        var mdhd = Child(d, mdia, "mdhd");
        var minf = Child(d, mdia, "minf");
        var stsd = Child(d, Child(d, minf, "stbl"), "stsd");

        uint trexDuration = 0, trexSize = 0;
        var mvex = Boxes(d, moov.Body, moov.End).FirstOrDefault(b => b.Type == "mvex");
        if (mvex.Type != null)
            foreach (var x in Boxes(d, mvex.Body, mvex.End).Where(b => b.Type == "trex" && U32(d, b.Body + 4) == trackId))
            { trexDuration = U32(d, x.Body + 12); trexSize = U32(d, x.Body + 16); }

        var samples = new List<(long Offset, uint Size, uint Duration)>();
        foreach (var moof in top.Where(b => b.Type == "moof"))
            foreach (var traf in Boxes(d, moof.Body, moof.End).Where(b => b.Type == "traf"))
            {
                var tfhd = Child(d, traf, "tfhd");
                var flags = U32(d, tfhd.Body) & 0xFFFFFF;
                if (U32(d, tfhd.Body + 4) != trackId) continue;
                var p = tfhd.Body + 8;
                long baseOffset = moof.Start;
                uint defDuration = trexDuration, defSize = trexSize;
                if ((flags & 0x1) != 0) { baseOffset = (long)BinaryPrimitives.ReadUInt64BigEndian(d.AsSpan(p)); p += 8; }
                if ((flags & 0x2) != 0) p += 4;
                if ((flags & 0x8) != 0) { defDuration = U32(d, p); p += 4; }
                if ((flags & 0x10) != 0) defSize = U32(d, p);

                var next = baseOffset;
                foreach (var trun in Boxes(d, traf.Body, traf.End).Where(b => b.Type == "trun"))
                {
                    var f = U32(d, trun.Body) & 0xFFFFFF;
                    var count = U32(d, trun.Body + 4);
                    var q = trun.Body + 8;
                    if ((f & 0x1) != 0) { next = baseOffset + (int)U32(d, q); q += 4; }
                    if ((f & 0x4) != 0) q += 4;
                    for (var i = 0; i < count; i++)
                    {
                        uint duration = defDuration, size = defSize;
                        if ((f & 0x100) != 0) { duration = U32(d, q); q += 4; }
                        if ((f & 0x200) != 0) { size = U32(d, q); q += 4; }
                        if ((f & 0x400) != 0) q += 4;
                        if ((f & 0x800) != 0) q += 4;
                        if (next < 0 || next + size > d.Length) throw new InvalidDataException("MP4 frammentato incompleto");
                        samples.Add((next, size, duration));
                        next += size;
                    }
                }
            }
        if (samples.Count == 0) throw new InvalidDataException("MP4 frammentato senza audio");

        var total = (ulong)samples.Sum(s => (long)s.Duration);
        var movieTotal = total * Timescale(d, mvhd) / Math.Max(1, Timescale(d, mdhd));

        // durate raggruppate (stts), dimensioni (stsz), pezzi (stsc/stco)
        var runs = new List<(uint Count, uint Duration)>();
        foreach (var s in samples)
            if (runs.Count > 0 && runs[^1].Duration == s.Duration) runs[^1] = (runs[^1].Count + 1, s.Duration);
            else runs.Add((1, s.Duration));
        var stts = Make("stts", Words(new uint[] { 0, (uint)runs.Count }.Concat(runs.SelectMany(r => new[] { r.Count, r.Duration })).ToArray()));
        var stsz = Make("stsz", Words(new uint[] { 0, 0, (uint)samples.Count }.Concat(samples.Select(s => s.Size)).ToArray()));
        var chunks = samples.Chunk(SamplesPerChunk).ToList();
        var map = new List<uint>();
        if (chunks.Count > 1) map.AddRange(new uint[] { 1, SamplesPerChunk, 1 });
        if (chunks.Count == 1 || chunks[^1].Length != SamplesPerChunk) map.AddRange(new[] { (uint)chunks.Count, (uint)chunks[^1].Length, 1u });
        var stsc = Make("stsc", Words(new uint[] { 0, (uint)(map.Count / 3) }.Concat(map).ToArray()));

        var ftyp = Make("ftyp", Encoding.ASCII.GetBytes("M4A "), Words(0), Encoding.ASCII.GetBytes("M4A mp42isom"));
        var smhd = Raw(d, Child(d, minf, "smhd"));
        var dinf = Raw(d, Child(d, minf, "dinf"));
        var hdlr = Raw(d, Child(d, mdia, "hdlr"));

        byte[] Moov(uint[] offsets)
        {
            var stco = Make("stco", Words(new uint[] { 0, (uint)offsets.Length }.Concat(offsets).ToArray()));
            var stbl = Make("stbl", Raw(d, stsd), stts, stsc, stsz, stco);
            var media = Make("mdia", WithDuration(d, mdhd, total), hdlr, Make("minf", smhd, dinf, stbl));
            return Make("moov", WithDuration(d, mvhd, movieTotal), Make("trak", WithDuration(d, tkhd, movieTotal), media));
        }

        // il moov ha la stessa lunghezza qualunque siano le posizioni: prima lo misuro, poi le scrivo giuste
        var dataStart = ftyp.Length + Moov(new uint[chunks.Count]).Length + 8;
        var positions = new uint[chunks.Count];
        long at = dataStart;
        for (var i = 0; i < chunks.Count; i++) { positions[i] = (uint)at; at += chunks[i].Sum(s => (long)s.Size); }
        var final = Moov(positions);

        var output = new byte[at];
        ftyp.CopyTo(output, 0);
        final.CopyTo(output, ftyp.Length);
        BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(dataStart - 8), (uint)(at - dataStart + 8));
        Encoding.ASCII.GetBytes("mdat", output.AsSpan(dataStart - 4));
        var w = dataStart;
        foreach (var s in samples) { Array.Copy(d, s.Offset, output, w, s.Size); w += (int)s.Size; }
        return output;
    }
}
