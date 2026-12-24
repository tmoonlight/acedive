using System.Net;
using System.Net.Sockets;

namespace ACEDive.QwenServer;

// One request, complete in memory.
internal sealed class Request(string method,string path,Dictionary<string,string> headers,byte[] body)
{
    public string Method { get; }=method;
    public string Path { get; }=path;
    public byte[] Body { get; }=body;
    public string Header(string name)=>headers.GetValueOrDefault(name,"");
    public bool Has(string name)=>headers.ContainsKey(name);
}

internal sealed class Response(int status,string type="",byte[]? body=null)
{
    public int Status { get; }=status;
    public string Type { get; }=type;
    public byte[] Body { get; }=body ?? [];
    public List<string> Headers { get; }=[];
    public static Response Json(object value,int status=200)=>
        new(status,"application/json; charset=utf-8",JsonSerializer.SerializeToUtf8Bytes(value));
}

// Just enough HTTP/1.1 for this service: IPv4 loopback only, small bodies, one answer
// per connection. HttpListener would need rights that a normal user may not have.
internal sealed class LocalHttp(int port,int maxBody,Func<Request,Task<Response>> handle)
{
    private const int MaxHead=16*1024, MaxConnections=16;
    private static readonly TimeSpan ReadLimit=TimeSpan.FromSeconds(30);
    private readonly TcpListener listener=new(IPAddress.Loopback,port) { ExclusiveAddressUse=true };
    private readonly TaskCompletionSource<bool> stopped=new();
    private readonly CancellationTokenSource stopping=new();
    private int open;
    private volatile bool closed;

    private sealed class Refused(int status) : Exception { public int Status { get; }=status; }

    public Uri Url=>new("http://127.0.0.1:"+((IPEndPoint)listener.LocalEndpoint).Port);
    public CancellationToken Stopping=>stopping.Token;
    // Done after the last answer went out.
    public Task Stopped=>stopped.Task;

    // SocketException: the port belongs to another program.
    public void Start()
    {
        listener.Start();
        _=Accept();
    }

    public void Stop()
    {
        lock (stopped)
        {
            if (closed) return;
            closed=true;
        }
        listener.Stop();
        stopping.Cancel();
        if (Thread.VolatileRead(ref open)==0) stopped.FinishLater(true);
    }

    private async Task Accept()
    {
        try
        {
            while (true)
            {
                var client=await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                if (Interlocked.Increment(ref open)>MaxConnections) { client.Close(); Leave(); }
                else _=Task.Run(()=>Serve(client));
            }
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException or InvalidOperationException) { }
    }

    private void Leave()
    {
        if (Interlocked.Decrement(ref open)==0 && closed) stopped.FinishLater(true);
    }

    private async Task Serve(TcpClient client)
    {
        try
        {
            using (client)
            {
                var stream=client.GetStream();
                Response response;
                // Reads cannot be cancelled. Closing the connection ends them.
                using (var limit=new CancellationTokenSource(ReadLimit))
                using (limit.Token.Register(client.Close))
                {
                    try { response=await Answer(await Read(stream).ConfigureAwait(false)).ConfigureAwait(false); }
                    catch (Refused no) { response=new Response(no.Status); }
                    limit.CancelAfter(Timeout.Infinite);
                    async Task<Response> Answer(Request request)
                    {
                        // The limit is for the sender. Transcribing may take longer.
                        limit.CancelAfter(Timeout.Infinite);
                        return await handle(request).ConfigureAwait(false);
                    }
                }
                client.SendTimeout=5000;
                var head=new StringBuilder($"HTTP/1.1 {response.Status} {Reason(response.Status)}\r\nConnection: close\r\nContent-Length: {response.Body.Length}\r\n");
                if (response.Type!="") head.Append("Content-Type: ").Append(response.Type).Append("\r\n");
                foreach (string line in response.Headers) head.Append(line).Append("\r\n");
                byte[] start=Encoding.ASCII.GetBytes(head.Append("\r\n").ToString());
                stream.Write(start,0,start.Length);
                stream.Write(response.Body,0,response.Body.Length);
                // Unread input would make Windows reset the connection and drop the answer.
                client.Client.Shutdown(SocketShutdown.Send);
                client.ReceiveTimeout=1000;
                var rest=new byte[8192];
                for (int total=0,n; total<4*maxBody && (n=stream.Read(rest,0,rest.Length))>0; total+=n) { }
            }
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or InvalidOperationException) { }
        finally { Leave(); }
    }

    private static string Reason(int status)=>status switch
    {
        200=>"OK",400=>"Bad Request",403=>"Forbidden",404=>"Not Found",405=>"Method Not Allowed",413=>"Payload Too Large",
        415=>"Unsupported Media Type",429=>"Too Many Requests",431=>"Request Header Fields Too Large",503=>"Service Unavailable",_=>"Error"
    };

    private async Task<Request> Read(NetworkStream stream)
    {
        var buffer=new byte[4096];
        int filled=0,used=0;
        async Task<int> More()
        {
            used=0;
            return filled=await stream.ReadAsync(buffer,0,buffer.Length).ConfigureAwait(false);
        }
        async Task<string> Line(int limit)
        {
            var line=new List<byte>();
            while (true)
            {
                if (used==filled && await More().ConfigureAwait(false)==0) throw new IOException("closed");
                byte b=buffer[used++];
                if (b=='\n') break;
                if (line.Count>=limit) throw new Refused(431);
                line.Add(b);
            }
            if (line.Count>0 && line[line.Count-1]=='\r') line.RemoveAt(line.Count-1);
            return Encoding.ASCII.GetString(line.ToArray());
        }
        async Task Take(byte[] target,int from,int count)
        {
            while (count>0)
            {
                if (used==filled && await More().ConfigureAwait(false)==0) throw new IOException("closed");
                int n=Math.Min(count,filled-used);
                Buffer.BlockCopy(buffer,used,target,from,n);
                used+=n;
                from+=n;
                count-=n;
            }
        }

        string[] first=(await Line(MaxHead).ConfigureAwait(false)).Split(' ');
        if (first.Length!=3 || !first[1].StartsWith("/",StringComparison.Ordinal) || first[2] is not ("HTTP/1.1" or "HTTP/1.0")) throw new Refused(400);
        var headers=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        for (int room=MaxHead; await Line(room).ConfigureAwait(false) is { Length: > 0 } line;)
        {
            if ((room-=line.Length)<=0) throw new Refused(431);
            int colon=line.IndexOf(':');
            // Two lengths or two hosts mean two readings of the same request.
            if (colon<=0 || line[0] is ' ' or '\t') throw new Refused(400);
            string name=line[..colon],value=line[(colon+1)..].Trim();
            if (!headers.ContainsKey(name)) headers[name]=value;
            else if (name.ToLowerInvariant() is "host" or "content-length" or "transfer-encoding" or "content-type") throw new Refused(400);
        }

        bool chunked=headers.TryGetValue("Transfer-Encoding",out var coding);
        if (chunked && (!coding!.Equals("chunked",StringComparison.OrdinalIgnoreCase) || headers.ContainsKey("Content-Length"))) throw new Refused(400);
        int length=0;
        if (headers.TryGetValue("Content-Length",out var size))
        {
            if (size.Length is 0 or >18 || size.Any(c=>c is < '0' or > '9')) throw new Refused(400);
            if (long.Parse(size)>maxBody) throw new Refused(413);
            length=int.Parse(size);
        }
        if ((chunked || length>0) && headers.TryGetValue("Expect",out var expect) && expect.Equals("100-continue",StringComparison.OrdinalIgnoreCase))
        {
            byte[] go=Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
            await stream.WriteAsync(go,0,go.Length).ConfigureAwait(false);
        }
        var body=new byte[length];
        await Take(body,0,length).ConfigureAwait(false);
        while (chunked)
        {
            string count=(await Line(1024).ConfigureAwait(false)).Split(';')[0].Trim();
            if (!int.TryParse(count,System.Globalization.NumberStyles.AllowHexSpecifier,null,out int part) || part<0) throw new Refused(400);
            if (part>maxBody-body.Length) throw new Refused(413);
            if (part>0)
            {
                int old=body.Length;
                Array.Resize(ref body,old+part);
                await Take(body,old,part).ConfigureAwait(false);
            }
            // The empty line after a chunk, or the optional trailers after the last one.
            while (await Line(1024).ConfigureAwait(false) is { Length: > 0 }) if (part>0) throw new Refused(400);
            if (part==0) break;
        }
        string path=first[1].Split('?')[0];
        return new Request(first[0],path,headers,body);
    }
}

// The fields of a multipart/form-data body.
internal sealed class Form
{
    private const int MaxParts=10, MaxValue=1024;
    private readonly List<(string Name,byte[] Data)> files=[];
    private readonly Dictionary<string,string> values=new(StringComparer.OrdinalIgnoreCase);

    public string this[string name]=>values.GetValueOrDefault(name,"");
    // Null unless the form has exactly one file, with this name.
    public byte[]? File(string name)=>files.Count==1 && files[0].Name.Equals(name,StringComparison.OrdinalIgnoreCase) ? files[0].Data : null;

    public static Form Parse(string type,byte[] body)
    {
        string boundary=Parameter(type,"boundary") ?? "";
        if (boundary.Length is 0 or >200) throw new InvalidDataException("boundary");
        var form=new Form();
        byte[] mark=Encoding.ASCII.GetBytes("--"+boundary);
        int at=Find(body,mark,0);
        for (int parts=0; at>=0; parts++)
        {
            at+=mark.Length;
            if (at+2<=body.Length && body[at]=='-' && body[at+1]=='-') return form;
            if (parts>=MaxParts) throw new InvalidDataException("parts");
            int head=Find(body,[13,10,13,10],at), end=Find(body,[13,10,..mark],at);
            if (head<0 || end<head+4) break;
            string lines=Encoding.UTF8.GetString(body,at,head-at);
            string disposition=lines.Split('\n').FirstOrDefault(l=>l.StartsWith("Content-Disposition:",StringComparison.OrdinalIgnoreCase)) ?? "";
            string name=Parameter(disposition,"name") ?? throw new InvalidDataException("name");
            var data=new byte[end-head-4];
            Buffer.BlockCopy(body,head+4,data,0,data.Length);
            if (Parameter(disposition,"filename")!=null || Parameter(disposition,"filename*")!=null) form.files.Add((name,data));
            else if (data.Length>MaxValue) throw new InvalidDataException("value");
            else form.values[name]=form.values.TryGetValue(name,out var before) ? before+","+Encoding.UTF8.GetString(data) : Encoding.UTF8.GetString(data);
            at=end+2;
        }
        throw new InvalidDataException("incomplete form");
    }

    private static int Find(byte[] data,byte[] part,int from)
    {
        for (int i=from; i<=data.Length-part.Length; i++)
        {
            int n=0;
            while (n<part.Length && data[i+n]==part[n]) n++;
            if (n==part.Length) return i;
        }
        return -1;
    }

    // name=value or name="value" after a semicolon.
    private static string? Parameter(string header,string name)
    {
        for (int i=header.IndexOf(';'); i>=0 && i<header.Length;)
        {
            i++;
            int equals=header.IndexOf('=',i);
            if (equals<0) return null;
            string key=header[i..equals].Trim();
            var value=new StringBuilder();
            i=equals+1;
            if (i<header.Length && header[i]=='"')
                for (i++; i<header.Length && header[i]!='"'; i++)
                {
                    if (header[i]=='\\' && i+1<header.Length && header[i+1] is '"' or '\\') i++;
                    value.Append(header[i]);
                }
            int next=header.IndexOf(';',Math.Min(i,header.Length));
            if (value.Length==0 && i<header.Length && header[i]!='"') value.Append(header[i..(next<0 ? header.Length : next)].Trim());
            if (key.Equals(name,StringComparison.OrdinalIgnoreCase)) return value.ToString();
            i=next;
        }
        return null;
    }
}
