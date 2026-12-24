namespace ACEDive.Speech;

internal static class Wave
{
    public static byte[] Encode(short[] audio)
    {
        int bytes=audio.Length*2;
        using var stream=new MemoryStream(44+bytes);
        using var writer=new BinaryWriter(stream);
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36+bytes);
        writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(Segments.Rate);
        writer.Write(Segments.Rate*2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(bytes);
        var data=new byte[bytes];
        Buffer.BlockCopy(audio,0,data,0,bytes);
        writer.Write(data);
        return stream.ToArray();
    }

    // The next bytes of the file as samples. The rest of the block stays silent.
    private static void Fill(Stream stream,short[] block,int bytes)
    {
        var data=new byte[bytes];
        for (int done=0,n; done<bytes; done+=n)
            if ((n=stream.Read(data,done,bytes-done))==0) throw new EndOfStreamException();
        Buffer.BlockCopy(data,0,block,0,bytes);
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
        Fill(stream,pcm,bytes);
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
            int n=Math.Min(block.Length*2,remaining);
            Fill(stream,block,n);
            remaining-=n;
            receive(block);
        }
        for (int i=0;i<Segments.EndFrames+12;i++) receive(new short[Segments.Frame]);
    }
}
