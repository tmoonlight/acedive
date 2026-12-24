using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace ACEDive;

// Small pieces later .NET versions ship with. Same names and rules as there, so the
// rest of the code reads the usual way.
internal static class Backport
{
    internal static IEnumerable<T> Append<T>(this IEnumerable<T> items,T last)
    {
        foreach (var item in items) yield return item;
        yield return last;
    }

    internal static IEnumerable<T> Prepend<T>(this IEnumerable<T> items,T first)
    {
        yield return first;
        foreach (var item in items) yield return item;
    }

    internal static IEnumerable<T> TakeLast<T>(this ICollection<T> items,int count)=>items.Skip(Math.Max(0,items.Count-count));

    internal static TValue GetValueOrDefault<TKey,TValue>(this Dictionary<TKey,TValue> map,TKey key,TValue missing=default!)=>
        map.TryGetValue(key,out var value) ? value : missing;

    internal static bool TryDequeue<T>(this Queue<T> queue,out T item)
    {
        bool any=queue.Count>0;
        item=any ? queue.Dequeue() : default!;
        return any;
    }

    internal static bool Contains(this string text,string part,StringComparison how)=>text.IndexOf(part,how)>=0;

    internal static Task<string> ReadAsStringAsync(this HttpContent content,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return content.ReadAsStringAsync();
    }

    // HttpClient has the whole body before it returns, so there is nothing left to cancel.
    internal static Task<byte[]> ReadAsByteArrayAsync(this HttpContent content,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return content.ReadAsByteArrayAsync();
    }

    // Stop waiting. The work itself goes on, and a failure nobody waits for is dropped.
    internal static async Task WaitAsync(this Task work,TimeSpan limit,CancellationToken token)
    {
        using var over=CancellationTokenSource.CreateLinkedTokenSource(token);
        if (await Task.WhenAny(work,Task.Delay(limit,over.Token)).ConfigureAwait(false)!=work)
        {
            _=work.ContinueWith(late=>_=late.Exception,TaskContinuationOptions.OnlyOnFaulted);
            token.ThrowIfCancellationRequested();
            throw new TimeoutException();
        }
        over.Cancel();
        await work.ConfigureAwait(false);
    }
    internal static Task WaitAsync(this Task work,TimeSpan limit)=>WaitAsync(work,limit,CancellationToken.None);
    internal static async Task<T> WaitAsync<T>(this Task<T> work,TimeSpan limit)
    {
        await WaitAsync((Task)work,limit,CancellationToken.None).ConfigureAwait(false);
        return await work.ConfigureAwait(false);
    }
    internal static async Task<T> WaitAsync<T>(this Task<T> work,CancellationToken token)
    {
        await WaitAsync((Task)work,TimeSpan.FromMilliseconds(-1),token).ConfigureAwait(false);
        return await work.ConfigureAwait(false);
    }

    // Whoever waits for the result continues on its own thread, not inside this call.
    internal static void FinishLater<T>(this TaskCompletionSource<T> source,T result)=>
        ThreadPool.QueueUserWorkItem(_=>source.TrySetResult(result));
}

internal static class Num
{
    internal static int Clamp(int value,int low,int high)=>value<low ? low : value>high ? high : value;
    internal static long Clamp(long value,long low,long high)=>value<low ? low : value>high ? high : value;
    internal static double Clamp(double value,double low,double high)=>value<low ? low : value>high ? high : value;
    internal static float Clamp(float value,float low,float high)=>value<low ? low : value>high ? high : value;
    internal static int Bits(uint value)
    {
        int count=0;
        for (; value!=0; value&=value-1) count++;
        return count;
    }
}

internal static class Clock
{
    [DllImport("kernel32")] private static extern ulong GetTickCount64();
    // Milliseconds since Windows started. Does not wrap after 49 days.
    internal static long Now=>(long)GetTickCount64();
    internal static TimeSpan Since(long timestamp)=>
        TimeSpan.FromSeconds((Stopwatch.GetTimestamp()-timestamp)/(double)Stopwatch.Frequency);
}

internal static class Os
{
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct Info
    {
        public int Size,Major,Minor,Build,Platform;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string Pack;
    }
    [DllImport("ntdll",CharSet=CharSet.Unicode)] private static extern int RtlGetVersion(ref Info info);

    // Environment.OSVersion reports Windows 8 to programs without the right manifest.
    private static readonly Version version=Read();
    private static Version Read()
    {
        var info=new Info { Size=Marshal.SizeOf(typeof(Info)) };
        return RtlGetVersion(ref info)==0 ? new Version(info.Major,info.Minor,info.Build) : Environment.OSVersion.Version;
    }
    internal static bool AtLeast(int major,int minor,int build)=>version>=new Version(major,minor,build);
}

internal static class Files
{
    [DllImport("kernel32",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern bool MoveFileExW(string from,string to,uint flags);

    internal static string Local=>Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    // Next to the running program, wherever it was started from.
    internal static string Beside(string name)=>Path.Combine(AppDomain.CurrentDomain.BaseDirectory,name);

    // C:\folder or \\server\share. Neither "C:folder" nor "\folder" says where it is.
    internal static bool Absolute(string path)
    {
        if (path.IndexOfAny(Path.GetInvalidPathChars())>=0) return false;
        static bool Slash(char c)=>c is '\\' or '/';
        return path.Length>=2 && Slash(path[0]) && Slash(path[1]) ||
            path.Length>=3 && path[1]==':' && Slash(path[2]) && char.ToUpperInvariant(path[0]) is >= 'A' and <= 'Z';
    }

    // Moves a finished file over the old one. Readers see either all of the old
    // content or all of the new.
    internal static void Replace(string from,string to)
    {
        if (MoveFileExW(from,to,1|8)) return;
        int code=Marshal.GetLastWin32Error();
        var reason=new Win32Exception(code);
        throw code==5 ? new UnauthorizedAccessException(reason.Message,reason) : new IOException(reason.Message,reason);
    }

    internal static void Store(string path,byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary=path+"."+Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temporary,content);
            Replace(temporary,path);
        }
        finally { File.Delete(temporary); }
    }
}

internal static class Secure
{
    internal static byte[] Random(int count)
    {
        var bytes=new byte[count];
        using var source=RandomNumberGenerator.Create();
        source.GetBytes(bytes);
        return bytes;
    }

    // The managed class refuses to run where Windows enforces FIPS. This one works on both.
    internal static byte[] Sha256(byte[] data)
    {
        using var hash=new SHA256CryptoServiceProvider();
        return hash.ComputeHash(data);
    }

    // Takes the same time wherever the first difference is.
    internal static bool Same(string a,string b)
    {
        byte[] x=Encoding.UTF8.GetBytes(a),y=Encoding.UTF8.GetBytes(b);
        int different=x.Length^y.Length;
        for (int i=0; i<x.Length && i<y.Length; i++) different|=x[i]^y[i];
        return different==0;
    }
}

// A short queue between one writer and one reader. The writer never waits.
internal sealed class Inbox<T>(int capacity)
{
    private readonly Queue<T> items=new();
    private readonly SemaphoreSlim ready=new(0);
    private bool closed;

    internal bool TryAdd(T item)
    {
        lock (items)
        {
            if (closed || items.Count>=capacity) return false;
            items.Enqueue(item);
        }
        ready.Release();
        return true;
    }

    internal void Close()
    {
        lock (items)
        {
            if (closed) return;
            closed=true;
        }
        ready.Release();
    }

    // Any is false once the queue is closed and everything in it was taken.
    internal async Task<(bool Any,T Item)> Take(CancellationToken token)
    {
        await ready.WaitAsync(token).ConfigureAwait(false);
        lock (items) return items.Count>0 ? (true,items.Dequeue()) : (false,default!);
    }
}
