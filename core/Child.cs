using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ACEDive;

// A helper process with private pipes. The Process class of .NET Framework does not
// fit: it hands every inheritable handle to the child, so a helper that stays around
// keeps the caller's pipes open. It fails when the environment has both PATH and Path.
// And on systems set to UTF-8 it starts the child's input with three extra bytes.
internal sealed class Child : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] private struct Security { public int Size; public nint Descriptor; public int Inherit; }
    [StructLayout(LayoutKind.Sequential)] private struct Startup
    {
        public int Size;
        public nint Reserved,Desktop,Title;
        public int X,Y,Width,Height,CharsX,CharsY,Fill,Flags;
        public short Show,Reserved2Size;
        public nint Reserved2,Input,Output,Error;
        public nint Attributes;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Created { public nint Process,Thread; public int ProcessId,ThreadId; }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] private struct Entry
    {
        public int Size,Usage,Id;
        public nint Heap;
        public int Module,Threads,Parent,Priority,Flags;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string File;
    }

    [DllImport("kernel32",SetLastError=true)] private static extern bool CreatePipe(out SafeFileHandle read,out SafeFileHandle write,ref Security security,int size);
    [DllImport("kernel32",SetLastError=true)] private static extern bool SetHandleInformation(SafeFileHandle handle,uint mask,uint flags);
    [DllImport("kernel32",CharSet=CharSet.Unicode,SetLastError=true)] private static extern SafeFileHandle CreateFileW(string name,uint access,uint share,
        ref Security security,uint mode,uint flags,nint template);
    [DllImport("kernel32",SetLastError=true)] private static extern bool InitializeProcThreadAttributeList(nint list,int count,int flags,ref nint size);
    [DllImport("kernel32",SetLastError=true)] private static extern bool UpdateProcThreadAttribute(nint list,uint flags,nint attribute,
        nint value,nint size,nint previous,nint returned);
    [DllImport("kernel32")] private static extern void DeleteProcThreadAttributeList(nint list);
    [DllImport("kernel32",CharSet=CharSet.Unicode,SetLastError=true)] private static extern bool CreateProcessW(string file,StringBuilder command,
        nint process,nint thread,bool inherit,uint flags,string? environment,string folder,ref Startup startup,out Created created);
    [DllImport("kernel32")] private static extern bool CloseHandle(nint handle);
    [DllImport("kernel32")] private static extern uint WaitForSingleObject(SafeProcessHandle handle,uint milliseconds);
    [DllImport("kernel32")] private static extern bool GetExitCodeProcess(SafeProcessHandle handle,out int code);
    [DllImport("kernel32")] private static extern bool TerminateProcess(nint handle,int code);
    [DllImport("kernel32")] private static extern nint OpenProcess(uint access,bool inherit,int id);
    [DllImport("kernel32")] private static extern bool GetProcessTimes(nint process,out long created,out long exited,out long kernel,out long user);
    [DllImport("kernel32")] private static extern nint CreateToolhelp32Snapshot(uint what,int id);
    [DllImport("kernel32",CharSet=CharSet.Unicode)] private static extern bool Process32FirstW(nint snapshot,ref Entry entry);
    [DllImport("kernel32",CharSet=CharSet.Unicode)] private static extern bool Process32NextW(nint snapshot,ref Entry entry);
    [DllImport("kernel32")] private static extern nint GetStdHandle(int which);
    [DllImport("kernel32",EntryPoint="SetHandleInformation")] private static extern bool SetStandard(nint handle,uint mask,uint flags);

    private const uint Inheritable=1, NoWindow=0x08000000, Unicode=0x400, Extended=0x80000;
    private const int UseHandles=0x100, HandleList=0x20002;

    private sealed class SafeProcessHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        internal SafeProcessHandle(nint handle) : base(true)=>SetHandle(handle);
        protected override bool ReleaseHandle()=>CloseHandle(handle);
    }

    private readonly SafeProcessHandle process;
    private readonly int id;
    // Null for a child without pipes.
    internal Stream? Input { get; }
    internal StreamReader? Output { get; }

    private Child(SafeProcessHandle process,int id,SafeFileHandle? input,SafeFileHandle? output)
    {
        this.process=process;
        this.id=id;
        if (input!=null) Input=new FileStream(input,FileAccess.Write,4096,false);
        if (output!=null) Output=new StreamReader(new FileStream(output,FileAccess.Read,4096,false),new UTF8Encoding(false));
    }

    // The pipes this program was given stay its own. Called once at startup.
    internal static void KeepOwnPipes()
    {
        foreach (int which in new[]{-10,-11,-12})
        {
            nint handle=GetStdHandle(which);
            if (handle!=0 && handle!=-1) SetStandard(handle,Inheritable,0);
        }
    }

    // environment: null passes on everything. pipes: false for a child that lives on.
    internal static Child Start(string file,IEnumerable<string> arguments,string folder,bool pipes=true,
        IEnumerable<KeyValuePair<string,string>>? environment=null)
    {
        var command=new StringBuilder(Quote(file));
        foreach (string argument in arguments) command.Append(' ').Append(Quote(argument));
        // Sorted by name and closed by an empty entry, as Windows expects.
        string? block=environment==null ? null : string.Concat(environment
            .OrderBy(e=>e.Key,StringComparer.OrdinalIgnoreCase).Select(e=>e.Key+"="+e.Value+"\0"))+"\0";
        var startup=new Startup { Size=Marshal.SizeOf(typeof(Startup)) };
        if (!pipes)
        {
            startup.Size-=IntPtr.Size;
            return new Child(Launch(false,ref startup,out int lasting),lasting,null,null);
        }

        var security=new Security { Size=Marshal.SizeOf(typeof(Security)),Inherit=1 };
        SafeFileHandle? inputRead=null,inputWrite=null,outputRead=null,outputWrite=null,nothing=null;
        nint list=0,handles=0;
        bool prepared=false;
        try
        {
            if (!CreatePipe(out inputRead,out inputWrite,ref security,0) || !CreatePipe(out outputRead,out outputWrite,ref security,0) ||
                !SetHandleInformation(inputWrite,Inheritable,0) || !SetHandleInformation(outputRead,Inheritable,0)) throw new Win32Exception();
            // Diagnostics of native libraries are of no use here.
            nothing=CreateFileW("NUL",0x40000000,3,ref security,3,0,0);
            if (nothing.IsInvalid) throw new Win32Exception();
            startup.Flags=UseHandles;
            nint[] given=[inputRead.DangerousGetHandle(),outputWrite.DangerousGetHandle(),nothing.DangerousGetHandle()];
            (startup.Input,startup.Output,startup.Error)=(given[0],given[1],given[2]);
            // Exactly these three, whatever else is inheritable in this program.
            nint size=0;
            InitializeProcThreadAttributeList(0,1,0,ref size);
            list=Marshal.AllocHGlobal(size);
            handles=Marshal.AllocHGlobal(IntPtr.Size*given.Length);
            Marshal.Copy(given,0,handles,given.Length);
            if (!InitializeProcThreadAttributeList(list,1,0,ref size)) throw new Win32Exception();
            prepared=true;
            if (!UpdateProcThreadAttribute(list,0,HandleList,handles,IntPtr.Size*given.Length,0,0)) throw new Win32Exception();
            startup.Attributes=list;
            var started=Launch(true,ref startup,out int number);
            var child=new Child(started,number,inputWrite,outputRead);
            inputWrite=outputRead=null;
            return child;
        }
        finally
        {
            if (prepared) DeleteProcThreadAttributeList(list);
            Marshal.FreeHGlobal(list);
            Marshal.FreeHGlobal(handles);
            inputRead?.Dispose();
            inputWrite?.Dispose();
            outputRead?.Dispose();
            outputWrite?.Dispose();
            nothing?.Dispose();
        }

        SafeProcessHandle Launch(bool inherit,ref Startup options,out int number)
        {
            if (!CreateProcessW(file,command,0,0,inherit,NoWindow|Unicode|(inherit ? Extended : 0),block,folder,ref options,out var created))
                throw new Win32Exception();
            CloseHandle(created.Thread);
            number=created.ProcessId;
            return new SafeProcessHandle(created.Process);
        }
    }

    // The rules CommandLineToArgvW reads by: backslashes count only before a quote.
    internal static string Quote(string argument)
    {
        if (argument.Length>0 && argument.IndexOfAny([' ','\t','\n','\v','"'])<0) return argument;
        var text=new StringBuilder("\"");
        int slashes=0;
        foreach (char c in argument)
        {
            if (c=='\\') { slashes++; continue; }
            text.Append('\\',c=='"' ? slashes*2+1 : slashes).Append(c);
            slashes=0;
        }
        return text.Append('\\',slashes*2).Append('"').ToString();
    }

    internal bool Wait(int milliseconds)=>WaitForSingleObject(process,(uint)milliseconds)==0;
    internal bool Exited=>Wait(0);
    internal int ExitCode=>GetExitCodeProcess(process,out int code) ? code : -1;

    // With everything it started. A Python environment runs the real interpreter as a
    // child of its own launcher.
    internal void Kill()
    {
        if (Exited) return;
        var family=new List<int> { id };
        nint snapshot=CreateToolhelp32Snapshot(2,0);
        if (snapshot!=-1)
        {
            var rows=new List<(int Id,int Parent)>();
            var entry=new Entry { Size=Marshal.SizeOf(typeof(Entry)) };
            for (bool more=Process32FirstW(snapshot,ref entry); more; more=Process32NextW(snapshot,ref entry)) rows.Add((entry.Id,entry.Parent));
            CloseHandle(snapshot);
            for (int i=0; i<family.Count; i++)
                foreach (var row in rows)
                    // Windows reuses numbers. A child is never older than its parent.
                    if (row.Parent==family[i] && !family.Contains(row.Id) && Born(row.Id)>=Born(family[i]) && Born(row.Id)>0) family.Add(row.Id);
        }
        foreach (int member in family)
        {
            nint handle=OpenProcess(1,false,member);
            if (handle==0) continue;
            TerminateProcess(handle,1);
            CloseHandle(handle);
        }
    }

    private static long Born(int number)
    {
        nint handle=OpenProcess(0x1000,false,number);
        if (handle==0) return 0;
        bool known=GetProcessTimes(handle,out long created,out _,out _,out _);
        CloseHandle(handle);
        return known ? created : 0;
    }

    public void Dispose()
    {
        try { Input?.Dispose(); }
        catch (IOException) { }
        Output?.Dispose();
        process.Dispose();
    }
}
