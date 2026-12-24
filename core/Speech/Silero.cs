using System.Runtime.InteropServices;

namespace ACEDive.Speech;

// The helpers and the VAD live only for this process. Do not put WhisperLocal
// on PATH or load a backend from the working directory of the host plugin.
internal sealed class Silero : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Parameters
    {
        public int Threads;
        [MarshalAs(UnmanagedType.I1)] public bool Gpu;
        public int Device;
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern nint LoadLibraryEx(string name,nint file,uint flags);
    [DllImport("kernel32.dll",CharSet=CharSet.Ansi,ExactSpelling=true)]
    private static extern nint GetProcAddress(nint module,string name);

    // Functions are taken from the exact files loaded below, never by library name.
    // Paths are UTF-8, closed by a zero.
    private const CallingConvention C=CallingConvention.Cdecl;
    [UnmanagedFunctionPointer(C)] private delegate void Log(int level,nint message,nint user);
    [UnmanagedFunctionPointer(C)] private delegate void SetLog(Log log,nint user);
    [UnmanagedFunctionPointer(C)] private delegate nint LoadBackend(byte[] file);
    [UnmanagedFunctionPointer(C)] private delegate nint Create(byte[] path,Parameters parameters);
    [UnmanagedFunctionPointer(C)] [return: MarshalAs(UnmanagedType.I1)]
    private delegate bool Detect(nint context,float[] samples,int length);
    [UnmanagedFunctionPointer(C)] private delegate int Count(nint context);
    [UnmanagedFunctionPointer(C)] private delegate nint Values(nint context);
    [UnmanagedFunctionPointer(C)] private delegate void Use(nint context);
    private static readonly Log Quiet=(_,_,_)=>{};
    private readonly Detect detect;
    private readonly Count count;
    private readonly Values values;
    private readonly Use reset,free;

    private static T Function<T>(nint module,string name) where T : class
    {
        nint address=GetProcAddress(module,name);
        return address!=0 ? (T)(object)Marshal.GetDelegateForFunctionPointer(address,typeof(T)) : throw new SpeechFault("VAD");
    }
    private static byte[] Utf8(string text)=>Encoding.UTF8.GetBytes(text+"\0");

    private readonly SpeechLevel level=new();
    private readonly float[] samples=new float[Segments.Frame],score=new float[1];
    private nint context;

    public static Silero Open()
    {
        // Only the local CPU VAD files are shared with Whisper. The Qwen path
        // has no dependency on the Whisper server, port or credential.
        string home=SpeechSettings.Home;
        using var config=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(home,"config.json")));
        string path=config.RootElement.GetProperty("vad_path").GetString() ?? throw new SpeechFault("VAD");
        return new Silero(Path.Combine(home,"bin"),Path.GetFullPath(Path.Combine(home,path)));
    }

    private Silero(string bin,string model)
    {
        nint Load(string name)
        {
            // LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32
            nint dll=LoadLibraryEx(Path.Combine(bin,name),0,0x100|0x800);
            // Windows 7 without its loader update rejects these flags. The older one
            // also searches the folder of the library first.
            if (dll==0 && Marshal.GetLastWin32Error()==87) dll=LoadLibraryEx(Path.Combine(bin,name),0,8);
            return dll!=0 ? dll : throw new SpeechFault("VAD");
        }
        if (!File.Exists(model)) throw new SpeechFault("VAD");
        var ggml=Load("ggml.dll");
        var whisper=Load("whisper.dll");
        detect=Function<Detect>(whisper,"whisper_vad_detect_speech_no_reset");
        count=Function<Count>(whisper,"whisper_vad_n_probs");
        values=Function<Values>(whisper,"whisper_vad_probs");
        reset=Function<Use>(whisper,"whisper_vad_reset_state");
        free=Function<Use>(whisper,"whisper_vad_free");
        Function<SetLog>(whisper,"whisper_log_set")(Quiet,0);
        if (Function<LoadBackend>(ggml,"ggml_backend_load")(Utf8(Path.Combine(bin,"ggml-cpu-x64.dll")))==0) throw new SpeechFault("VAD");
        context=Function<Create>(whisper,"whisper_vad_init_from_file_with_params")(Utf8(model),new Parameters { Threads=1 });
        if (context==0) throw new SpeechFault("VAD");
        // no_reset preserves even the first frame's state. Initialize the LSTM
        // explicitly, just as we do at every subsequent utterance boundary.
        Reset();
    }

    public float Score(short[] frame)
    {
        level.Analyze(frame,samples);
        if (!detect(context,samples,samples.Length) || count(context)!=1) throw new SpeechFault("VAD");
        nint p=values(context);
        if (p==0) throw new SpeechFault("VAD");
        Marshal.Copy(p,score,0,1);
        return score[0] is >=0 and <=1 ? score[0] : throw new SpeechFault("VAD");
    }
    public void Reset()
    {
        level.Reset();
        reset(context);
    }
    public void Dispose()
    {
        if (context!=0) free(context);
        context=0;
    }
}
