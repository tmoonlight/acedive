using System.Text;

namespace ACEDive.Speech;

internal static class Wave
{
    public static byte[] Encode(short[] audio)
    {
        int bytes=audio.Length*2;
        using var stream=new MemoryStream(44+bytes);
        using var writer=new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(36+bytes);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(Segments.Rate);
        writer.Write(Segments.Rate*2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(bytes);
        writer.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(audio.AsSpan()));
        return stream.ToArray();
    }

    private static int ReadHeader(Stream stream)
    {
        using var reader=new BinaryReader(stream,Encoding.UTF8,leaveOpen:true);
        string Id()=>Encoding.ASCII.GetString(reader.ReadBytes(4));
        if (Id()!="RIFF") throw new SpeechFault("WAV");
        reader.ReadUInt32();
        if (Id()!="WAVE") throw new SpeechFault("WAV");
        bool mono=false;
        while (stream.Position+8<=stream.Length)
        {
            var id=Id();
            long size=reader.ReadUInt32(), end=stream.Position+size;
            if (end>stream.Length) throw new SpeechFault("WAV");
            if (id=="fmt " && size>=16)
            {
                mono=reader.ReadUInt16()==1 && reader.ReadUInt16()==1 && reader.ReadUInt32()==Segments.Rate
                    && reader.ReadUInt32()==Segments.Rate*2 && reader.ReadUInt16()==2 && reader.ReadUInt16()==16;
            }
            if (id=="data" && mono && size%2==0 && size is >0 and <=int.MaxValue)
                return (int)size;
            stream.Position=end+(size%2);
        }
        throw new SpeechFault("WAV");
    }

    public static short[] Decode(Stream stream)
    {
        int bytes=ReadHeader(stream);
        if (bytes>60*Segments.Rate*2) throw new SpeechFault("WAV");
        var pcm=new short[bytes/2];
        stream.ReadExactly(System.Runtime.InteropServices.MemoryMarshal.AsBytes(pcm.AsSpan()));
        return pcm;
    }

    // A file never opens a recording device.
    public static void Replay(string file,Action<short[]> receive,CancellationToken token)
    {
        using var stream=File.OpenRead(file);
        int remaining=ReadHeader(stream);
        while (remaining>0)
        {
            token.ThrowIfCancellationRequested();
            var block=new short[Segments.Frame];
            var bytes=System.Runtime.InteropServices.MemoryMarshal.AsBytes(block.AsSpan());
            int n=Math.Min(bytes.Length,remaining);
            stream.ReadExactly(bytes[..n]);
            remaining-=n;
            receive(block);
        }
        for (int i=0;i<Segments.EndFrames+12;i++) receive(new short[Segments.Frame]);
    }
}
