using System.Runtime.InteropServices;

namespace ACEDive.Speech;

internal static class Microphone
{
    [StructLayout(LayoutKind.Sequential,Pack=2)]
    private struct Format
    {
        public ushort Encoding,Channels;
        public uint Rate,BytesPerSecond;
        public ushort Align,Bits,Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Header
    {
        public nint Data;
        public uint Size,Recorded;
        public nuint User;
        public uint Flags,Loops;
        public nint Next,Reserved;
    }
    private const string WinMM="winmm.dll";
    private const int EventCallback=0x50000, Done=1, Bytes=Segments.Frame*sizeof(short);
    private static readonly int Size=Marshal.SizeOf(typeof(Header));

    [DllImport(WinMM)] private static extern int waveInOpen(out nint device,uint index,in Format format,
        nint callback,nint instance,uint flags);
    [DllImport(WinMM)] private static extern int waveInPrepareHeader(nint device,nint header,int size);
    [DllImport(WinMM)] private static extern int waveInAddBuffer(nint device,nint header,int size);
    [DllImport(WinMM)] private static extern int waveInStart(nint device);
    [DllImport(WinMM)] private static extern int waveInReset(nint device);
    [DllImport(WinMM)] private static extern int waveInUnprepareHeader(nint device,nint header,int size);
    [DllImport(WinMM)] private static extern int waveInClose(nint device);

    private static void Check(int result)
    {
        if (result!=0) throw new SpeechFault("MIC");
    }

    public static void Capture(string deviceId,Action<short[]> receive,CancellationToken token)
    {
        var pcm=new Format { Encoding=1, Channels=1, Rate=Segments.Rate, BytesPerSecond=Segments.Rate*2,
                             Align=2,Bits=16 };
        using var signal=new AutoResetEvent(false);
        WaitHandle[] events=[token.WaitHandle,signal];
        var headers=new nint[16];
        uint index=RecordingDevices.Resolve(deviceId);
        Check(waveInOpen(out var device,index,in pcm,signal.SafeWaitHandle.DangerousGetHandle(),0,EventCallback));
        int prepared=0;
        try
        {
            RecordingDevices.Verify(device,deviceId);
            for (int i=0;i<headers.Length;i++)
            {
                nint address=headers[i]=Marshal.AllocHGlobal(Size+Bytes);
                // As object: the generic overload is newer than .NET Framework 4.5.
                Marshal.StructureToPtr((object)new Header { Data=address+Size,Size=Bytes },address,false);
                Check(waveInPrepareHeader(device,address,Size));
                prepared++;
                Check(waveInAddBuffer(device,address,Size));
            }
            Check(waveInStart(device));
            int next=0;
            var buffer=new short[Segments.Frame];
            var frames=new CaptureFrames(receive);
            long lastData=Clock.Now;
            while (!token.IsCancellationRequested)
            {
                int wake=WaitHandle.WaitAny(events,4000);
                if (wake==0) return;
                if (wake==WaitHandle.WaitTimeout) throw new SpeechFault("MIC");
                while (!token.IsCancellationRequested)
                {
                    var address=headers[next];
                    var h=(Header)Marshal.PtrToStructure(address,typeof(Header));
                    if ((h.Flags & Done)==0) break;
                    if (h.Recorded>Bytes || h.Recorded%2!=0) throw new SpeechFault("MIC");
                    int count=(int)h.Recorded/2;
                    if (count>0)
                    {
                        Marshal.Copy(h.Data,buffer,0,count);
                        lastData=Clock.Now;
                    }
                    else if (Clock.Now-lastData>=4000) throw new SpeechFault("MIC");
                    Check(waveInAddBuffer(device,address,Size));
                    next=(next+1)%headers.Length;
                    frames.Add(buffer,0,count);
                }
            }
        }
        finally
        {
            waveInReset(device);
            for (int i=0;i<headers.Length;i++)
            {
                // Never free memory still owned by a failed driver. This
                // single-session helper exits immediately after capture ends.
                if (i>=prepared || waveInUnprepareHeader(device,headers[i],Size)==0)
                    Marshal.FreeHGlobal(headers[i]);
            }
            waveInClose(device);
        }
    }
}
