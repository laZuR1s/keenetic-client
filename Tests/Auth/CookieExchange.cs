using KeeneticClients;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;

// HttpClient's real HTTP/1.1 serializer and cookie jar, with an in-memory stream instead of a socket.
internal static class CookieExchange
{
    internal static async Task Check()
    {
        const string offer = "WWW-Authenticate: x-ndw4-interactive endpoint=\"/auth\" data=\"e30=\", x-ndw2-interactive realm=\"Lab\" challenge=\"example\"\r\n";
        const string legacy = "X-NDM-Realm: Lab\r\nX-NDM-Challenge: example\r\n";
        var steps = new Queue<Wire>([
            new("401 Unauthorized", offer+legacy+"Set-Cookie: sid=first; Path=/\r\n"),
            new("401 Unauthorized", ""),
            new("401 Unauthorized", legacy+"Set-Cookie: sid=fresh; Path=/\r\n"),
            new("200 OK", "Set-Cookie: sid=rotated; Path=/\r\n"),
            new("200 OK", "")
        ]);
        var all = steps.ToArray();
        var cookies = new CookieContainer();
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseProxy = false, CookieContainer = cookies,
            ConnectCallback = (_,_) => ValueTask.FromResult<Stream>(steps.Dequeue())
        };
        using var api = new RouterApi(new Uri("http://router.invalid:8888/"),handler,cookies);
        await api.SignIn("tester",Fake.Password);
        string[] paths = ["GET /auth","POST /auth","GET /auth","POST /auth","GET /rci/show/ip/policy"];
        string?[] values = [null,"first",null,"fresh","rotated"];
        for (int i=0;i<all.Length;i++)
        {
            string request = Encoding.ASCII.GetString(all[i].Sent.ToArray());
            if (!request.StartsWith(paths[i]+" HTTP/1.1") || request.Contains("Transfer-Encoding: chunked") ||
                (values[i]==null ? request.Contains("Cookie:") : !request.Contains("Cookie: sid="+values[i]+"\r\n")))
                throw new Exception($"HTTP exchange failed at step {i}");
        }
    }

    private sealed class Wire(string status,string headers) : Stream
    {
        private readonly MemoryStream reply = new(Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {status}\r\n{headers}Content-Length: 2\r\nConnection: close\r\n\r\n{{}}"));
        internal readonly MemoryStream Sent = new();
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position {get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
        public override void Flush() { }
        public override int Read(byte[] buffer,int offset,int size)=>reply.Read(buffer,offset,size);
        public override void Write(byte[] buffer,int offset,int size)=>Sent.Write(buffer,offset,size);
        public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
        public override void SetLength(long value)=>throw new NotSupportedException();
    }
}
