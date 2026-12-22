using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace ACEDive.Speech;

internal sealed record RecordingDevice(string Id,string Name,uint Index)
{
    public override string ToString()=>Name;
}

internal static class RecordingDevices
{
    private const string WinMM="winmm.dll";
    private const uint Preferred=0x2015, FunctionId=0x811;
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct Caps
    {
        public ushort Manufacturer,Product;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] public string Name;
        public uint Formats;
        public ushort Channels,Reserved;
    }
    [DllImport(WinMM)] private static extern uint waveInGetNumDevs();
    [DllImport(WinMM,CharSet=CharSet.Unicode)]
    private static extern int waveInGetDevCapsW(nuint id,out Caps caps,int size);
    [DllImport(WinMM,EntryPoint="waveInMessage",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern int ReadId(nint index,uint message,[Out] StringBuilder id,nuint bytes);
    [DllImport(WinMM,EntryPoint="waveInMessage")]
    private static extern int PreferredIndex(nint mapper,uint message,out uint index,out uint flags);
    [DllImport(WinMM)] private static extern int waveInGetID(nint device,out uint index);

    private static string Endpoint(uint index)
    {
        var text=new StringBuilder(512);
        return ReadId((nint)index,FunctionId,text,1024)==0 ? text.ToString() : "";
    }

    // Legacy waveIn caps truncate names at 31 characters. Use the endpoint
    // properties for a full label, never for selecting the device.
    private static string Label(string endpoint,string fallback)
    {
        string part=endpoint[(endpoint.LastIndexOf('.')+1)..];
        if (!Guid.TryParse(part,out var id)) return fallback;
        try
        {
            using var properties=Registry.LocalMachine.OpenSubKey(
                $@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture\{id:B}\Properties");
            if (properties?.GetValue("{a45c254e-df1c-4efd-8020-67d146a850e0},2") is string role &&
                properties.GetValue("{b3f8fa53-0004-438e-9003-51a46e139bfc},6") is string name)
                return $"{role} ({name})";
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException) { }
        return fallback;
    }

    public static List<RecordingDevice> List()
    {
        var items=new List<RecordingDevice>();
        uint count=waveInGetNumDevs();
        for (uint index=0;index<count;index++)
        {
            if (waveInGetDevCapsW(index,out var caps,Marshal.SizeOf<Caps>())!=0) continue;
            string endpoint=Endpoint(index);
            if (endpoint!="") items.Add(new(endpoint,Label(endpoint,caps.Name),index));
        }
        string? preferred=PreferredIndex(-1,Preferred,out uint number,out _)==0
            ? items.Find(d=>d.Index==number)?.Name : null;
        items.Insert(0,new("",preferred==null ? "系统默认" : "系统默认 · "+preferred,uint.MaxValue));
        return items;
    }

    public static uint Resolve(string id,IEnumerable<RecordingDevice>? devices=null)
    {
        if (id=="") return uint.MaxValue;
        return (devices??List()).FirstOrDefault(d=>d.Id.Equals(id,StringComparison.OrdinalIgnoreCase))?.Index
            ?? throw new SpeechFault("DEVICE");
    }

    public static void Verify(nint device,string id)
    {
        if (id!="" && (waveInGetID(device,out uint index)!=0 ||
            !Endpoint(index).Equals(id,StringComparison.OrdinalIgnoreCase))) throw new SpeechFault("DEVICE");
    }
}
