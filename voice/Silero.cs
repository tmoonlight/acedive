using System.Runtime.InteropServices;

namespace ACEDive.Speech;

// The helpers and the VAD live only for this process. Do not put WhisperLocal
// on PATH or load a backend from the working directory of the host plugin.
internal sealed class Silero : IDisposable
{
    private const string Whisper="whisper.dll";
    [StructLayout(LayoutKind.Sequential)]
    private struct Parameters
    {
        public int Threads;
        [MarshalAs(UnmanagedType.I1)] public bool Gpu;
        public int Device;
    }
    private delegate void Log(int level, nint message, nint user);
    private static readonly Log Quiet=(_,_,_)=>{};

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    private static extern nint LoadLibraryEx(string name,nint file,uint flags);
    [DllImport("ggml.dll",CharSet=CharSet.Ansi)]
    private static extern nint ggml_backend_load([MarshalAs(UnmanagedType.LPUTF8Str)] string file);
    [DllImport(Whisper)] private static extern void whisper_log_set(Log log,nint user);
    [DllImport(Whisper)] private static extern nint whisper_vad_init_from_file_with_params(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string path,Parameters parameters);
    [DllImport(Whisper)] [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool whisper_vad_detect_speech_no_reset(nint ctx,float[] samples,int length);
    [DllImport(Whisper)] private static extern int whisper_vad_n_probs(nint ctx);
    [DllImport(Whisper)] private static extern nint whisper_vad_probs(nint ctx);
    [DllImport(Whisper)] private static extern void whisper_vad_reset_state(nint ctx);
    [DllImport(Whisper)] private static extern void whisper_vad_free(nint ctx);

    private readonly SpeechLevel level=new();
    private readonly float[] samples=new float[Segments.Frame];
    private nint context;

    public static Silero Open()
    {
        // Only the local CPU VAD files are shared with Whisper. The Qwen path
        // has no dependency on the Whisper server, port or credential.
        string home=SpeechSettings.Home;
        using var config=System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(home,"config.json")));
        string path=config.RootElement.GetProperty("vad_path").GetString() ?? throw new SpeechFault("VAD");
        return new Silero(Path.Combine(home,"bin"),Path.GetFullPath(path,home));
    }

    private Silero(string bin,string model)
    {
        nint Load(string name)
        {
            // LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32
            nint dll=LoadLibraryEx(Path.Combine(bin,name),0,0x100|0x800);
            return dll!=0 ? dll : throw new SpeechFault("VAD");
        }
        if (!File.Exists(model)) throw new SpeechFault("VAD");
        var ggml=Load("ggml.dll");
        var whisper=Load(Whisper);
        NativeLibrary.SetDllImportResolver(typeof(Silero).Assembly,
            (name,_,_)=>name switch { "ggml.dll"=>ggml, Whisper=>whisper, _=>0 });
        whisper_log_set(Quiet,0);
        if (ggml_backend_load(Path.Combine(bin,"ggml-cpu-x64.dll"))==0) throw new SpeechFault("VAD");
        context=whisper_vad_init_from_file_with_params(model,new Parameters { Threads=1 });
        if (context==0) throw new SpeechFault("VAD");
        // no_reset preserves even the first frame's state. Initialize the LSTM
        // explicitly, just as we do at every subsequent utterance boundary.
        Reset();
    }

    public float Score(short[] frame)
    {
        level.Analyze(frame,samples);
        if (!whisper_vad_detect_speech_no_reset(context,samples,samples.Length) ||
            whisper_vad_n_probs(context)!=1) throw new SpeechFault("VAD");
        var p=whisper_vad_probs(context);
        if (p==0) throw new SpeechFault("VAD");
        var result=BitConverter.Int32BitsToSingle(Marshal.ReadInt32(p));
        return result is >=0 and <=1 ? result : throw new SpeechFault("VAD");
    }
    public void Reset()
    {
        level.Reset();
        whisper_vad_reset_state(context);
    }
    public void Dispose()
    {
        if (context!=0) whisper_vad_free(context);
        context=0;
    }
}
