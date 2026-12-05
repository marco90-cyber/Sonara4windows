using System.Buffers.Binary;
using System.Text;
using Sonara.Core.Audio;
using Xunit;

public class Mp4DefragTests
{
    private static byte[] Box(string type, params byte[][] parts)
    {
        var body = parts.SelectMany(p => p).ToArray();
        return U((uint)(body.Length + 8)).Concat(Encoding.ASCII.GetBytes(type)).Concat(body).ToArray();
    }

    private static byte[] U(params uint[] v)
    {
        var r = new byte[v.Length * 4];
        for (var i = 0; i < v.Length; i++) BinaryPrimitives.WriteUInt32BigEndian(r.AsSpan(i * 4), v[i]);
        return r;
    }

    private static byte[] Fragment(byte[] audio)
    {
        // un solo campione per frammento, posizione relativa all'inizio del moof
        byte[] Moof(uint offset) => Box("moof", Box("traf",
            Box("tfhd", U(0x020000, 1)),
            Box("trun", U(0x000301, 1, offset, 1024, (uint)audio.Length))));
        var size = (uint)Moof(0).Length;
        return Moof(size + 8).Concat(Box("mdat", audio)).ToArray();
    }

    private static byte[] Sample()
    {
        var head = U(0, 0, 0, 44100, 0); // versione, creazione, modifica, scala dei tempi, durata
        var moov = Box("moov", Box("mvhd", head),
            Box("trak", Box("tkhd", U(0, 0, 0, 1, 0, 0)),
                Box("mdia", Box("mdhd", head), Box("hdlr", U(0, 0)),
                    Box("minf", Box("smhd", U(0, 0)), Box("dinf"), Box("stbl", Box("stsd", U(0, 0)))))));
        return Box("ftyp", U(0)).Concat(moov).Concat(Fragment(new byte[] { 1, 2, 3 })).Concat(Fragment(new byte[] { 4, 5 })).ToArray();
    }

    [Fact]
    public void JoinsFragmentsIntoOneMdat()
    {
        var r = Mp4Defrag.Convert(Sample());
        Assert.NotNull(r);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, r![^5..]);
        var text = Encoding.Latin1.GetString(r);
        Assert.DoesNotContain("moof", text);
        // la posizione scritta in stco punta all'inizio dell'audio
        var stco = text.IndexOf("stco", StringComparison.Ordinal);
        Assert.Equal((uint)(r.Length - 5), BinaryPrimitives.ReadUInt32BigEndian(r.AsSpan(stco + 12)));
    }

    [Fact]
    public void LeavesNormalFilesAlone() => Assert.Null(Mp4Defrag.Convert(Mp4Defrag.Convert(Sample())!));
}
