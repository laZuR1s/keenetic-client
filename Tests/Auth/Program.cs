using KeeneticClients;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

var count = 0;
void Pass(string label, bool valid)
{
    if (!valid) throw new Exception(label);
    Console.WriteLine("PASS " + label);
    count++;
}

Pass("address parsing", LoginWindow.ParseAddress("  router.invalid:8080 ") == new Uri("http://router.invalid:8080/") &&
    LoginWindow.ParseAddress("https://router.invalid:444/") == Fake.Origin &&
    new[]{"http://user:pass@router.invalid","ftp://router.invalid","http://router.invalid/path","https://router.invalid/?x=1","router.invalid:0","router.invalid\n.invalid"}.All(x=>LoginWindow.ParseAddress(x)==null));

await CookieExchange.Check();
Pass("HTTP transport, new session on fallback and cookie rotation",true);

foreach (var (scenario, posts, expected) in new (string,int,LoginError?)[]
{
    ("legacy",1,null), ("header-only",1,null), ("modern",3,null), ("both",3,null),
    ("fallback",2,null), ("already",0,null), ("wrong",1,LoginError.Rejected),
    ("refused",1,LoginError.Rejected), ("bad-proof",2,LoginError.Rejected),
    ("bad-signature",2,LoginError.Signature), ("bad-final",3,LoginError.Rejected),
    ("bad-nonce",1,LoginError.Unsupported), ("bad-memory",1,LoginError.Unsupported),
    ("bad-data",1,LoginError.Unsupported), ("unsupported",0,LoginError.Unsupported),
    ("unknown-scheme",0,LoginError.Unsupported), ("modern-only-empty",1,LoginError.Unsupported),
    ("no-signature",2,LoginError.Rejected), ("denied-auth",0,LoginError.Denied),
    ("foreign",0,LoginError.Unsupported), ("redirect",0,LoginError.Address),
    ("limited",0,LoginError.Limited), ("forbidden",1,LoginError.Denied),
    ("denied-data",1,LoginError.Denied), ("post-login",1,LoginError.Data),
    ("expired-immediately",1,LoginError.Data), ("offline",0,LoginError.Offline),
    ("timeout",0,LoginError.Timeout), ("tls",0,LoginError.Certificate)
})
{
    var stub = new Fake(scenario);
    using var api = stub.Api();
    LoginError? seen = null;
    try { await api.SignIn("tester",Fake.Password); }
    catch (LoginException error)
    {
        seen=error.Reason;
        if(error.Message.Contains(Fake.Password) || error.Message.Contains("sensitive")) throw new Exception("sensitive error");
    }
    Pass(scenario,seen==expected && stub.Posts==posts && stub.Gets==(scenario=="fallback"?2:1) &&
        stub.Reads==(expected==null || scenario is "denied-data" or "post-login" or "expired-immediately"?1:0));
}

foreach (var scenario in new[]{"recover","recover-modern","recover-rejected","repeat-401","recover-timeout","wrong-origin"})
{
    var stub=new Fake(scenario);
    using var api=stub.Api();
    api.BeginAction();
    var ok=scenario is "recover" or "recover-modern";
    for (int n=0;n<3;n++)
    {
        api.BeginAction();
        try { await api.ReadState(); if(!ok) throw new Exception("unexpected recovery"); }
        catch(HttpRequestException) when (!ok) { }
    }
    Pass(scenario,stub.Gets==(scenario=="wrong-origin"?0:1) && stub.Posts==(scenario switch
        { "recover-modern"=>3,"wrong-origin"=>0,_=>1 }));
}
{
    var stub=new Fake("concurrent");
    using var api=stub.Api();
    api.BeginAction();
    var one=api.ReadState();
    var two=api.ReadState();
    stub.Gate.SetResult();
    await Task.WhenAll(one,two);
    Pass("shared session recovery",stub.Posts==1 && stub.Gets==1);
}
foreach(var reason in Enum.GetValues<LoginError>())
{
    Ui.SetCulture(false); var ru=new LoginException(reason).Message;
    Ui.SetCulture(true); var en=new LoginException(reason).Message;
    Pass("localization "+reason,ru.Any(c=>c>='А'&&c<='я') && en.All(char.IsAscii) && ru!=en);
}
Console.WriteLine($"{count} checks passed");

// No DNS, sockets, real credentials or disk-backed session storage. Only sign-in POSTs are accepted.
sealed class Fake(string mode): HttpMessageHandler
{
    internal static readonly Uri Origin=new("https://router.invalid:444/");
    internal const string Password=" demo-Пример#1 ";
    private readonly CookieContainer cookies=new();
    private bool signedIn;
    private string? nonce, message, signature;
    internal int Gets,Posts,Reads;
    internal readonly TaskCompletionSource Gate=new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal RouterApi Api()=>new(Origin,this,cookies) {
        SavedLogin=()=>new(mode=="wrong-origin"?new Uri("http://router.invalid/"):Origin,"tester",Password)
    };

    // Reference keys for this synthetic password and salt calculated independently with Node.js crypto.argon2Sync.
    private const string Client="063b2fc8f29d2cfe4bf2ec63aa065ffb8a5600bd7edcff95425bf9c6981eebb425b8f1251e06b2e8b33319f205051715c215135abb57980516d94c89b4fd950d";
    private const string Stored="f03b2e803e1abac304c2a7b7cb7fbfd044a229e5cfe6268fb51b2752b3b6234fa797b3219e42ae9536c81f8363fc396a226840d918e3edbb0bb9c0b9fbd0383d";
    private const string Server="68e99af8aa81df5df4d562fc33279ae85ce1896b87382b77436a326636768f158749df3333d457ebb82c4e07cde8049506188b1de138aa74456665719ee05ae0";
    private static byte[] Mac(string key,string text) => HMACSHA3_512.HashData(Convert.FromHexString(key),Encoding.UTF8.GetBytes(text));
    private static string Proof(string text)=>Convert.ToBase64String(Mac(Stored,text).Zip(Convert.FromHexString(Client),(a,b)=>(byte)(a^b)).ToArray());
    private static void Require(bool ok){if(!ok)throw new Exception("Unexpected sign-in request");}

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken cancel)
    {
        var path=req.RequestUri!.AbsolutePath;
        Require(req.RequestUri.GetLeftPart(UriPartial.Authority)==Origin.GetLeftPart(UriPartial.Authority) &&
            req.Headers.Referrer==Origin && req.Headers.GetValues("Origin").Single()=="https://router.invalid:444" &&
            req.Headers.GetValues("X-Requested-With").Single()=="XMLHttpRequest");
        HttpResponseMessage Reply(int code,string body="{}")=>new((HttpStatusCode)code){Content=new StringContent(body)};
        HttpResponseMessage Data(object fields,int code=401)
        {
            var r=Reply(code);
            r.Headers.Add("X-Ndm-Data",Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(fields)).TrimEnd('='));
            return r;
        }
        if(path!="/auth")
        {
            Require(req.Method==HttpMethod.Get && path is "/rci/show/ip/policy" or "/rci/show/ip/hotspot");
            Reads++;
            if (!signedIn || mode=="expired-immediately" || mode=="repeat-401" && Reads>2) return Reply(401);
            if (mode=="denied-data")return Reply(403);
            if (mode=="post-login")return Reply(200,"sensitive");
            return Reply(200,path.EndsWith("hotspot") ? "{\"host\":[]}" : "{}");
        }
        if(req.Method==HttpMethod.Get)
        {
            Gets++;
            if(mode=="concurrent") await Gate.Task;
            if(mode=="offline")throw new HttpRequestException("sensitive");
            if(mode=="timeout")throw new TaskCanceledException();
            if(mode=="tls")throw new HttpRequestException(HttpRequestError.SecureConnectionError,"sensitive");
            if(mode=="redirect")return Reply(302);
            if(mode=="limited")return Reply(429);
            if(mode=="denied-auth")return Reply(403);
            if(mode=="already"){signedIn=true;return Reply(200);}
            if(mode=="unsupported")return Reply(401);
            var r=Reply(401);
            Require(cookies.GetCookieHeader(Origin)=="");
            cookies.SetCookies(Origin,"sid=challenge; Path=/; Secure");
            var legacy="x-ndw2-interactive realm=\"Lab\" challenge=\"example\"";
            var modern="X-Ndw4-Interactive endpoint=\"/auth\" data=\"e30=\"";
            if(mode=="foreign")modern="x-ndw4-interactive endpoint=\"https://other.invalid/auth\"";
            if(mode=="header-only")r.Headers.TryAddWithoutValidation("WWW-Authenticate",legacy);
            else if(mode is "modern" or "modern-only-empty")r.Headers.TryAddWithoutValidation("WWW-Authenticate",modern);
            else
            {
                r.Headers.Add("X-NDM-Realm","Lab");
                r.Headers.Add("X-NDM-Challenge","example");
                if(mode=="unknown-scheme")r.Headers.TryAddWithoutValidation("WWW-Authenticate","x-future-interactive");
                if(mode is "both" or "fallback" or "refused" or "foreign" or "recover-modern" or "no-signature" || mode.StartsWith("bad-"))
                    r.Headers.TryAddWithoutValidation("WWW-Authenticate",legacy+", "+modern);
            }
            return r;
        }
        Require(req.Method==HttpMethod.Post && req.Content?.Headers.ContentType?.MediaType=="application/json");
        Posts++;
        var body=JsonSerializer.Deserialize<Dictionary<string,string>>(await req.Content!.ReadAsStringAsync(cancel))!;
        Require(body["login"]=="tester" && !body.Values.Contains(Password));
        if(body.ContainsKey("password"))
        {
            Require(body["password"]=="26f6fba9838e5086582fc22e0fc3f3b214505b06839cc5043ac1cee89fcd83bf");
            if(mode is "wrong" or "recover-rejected")return Reply(401);
            if(mode=="recover-timeout")throw new TaskCanceledException();
            if(mode=="forbidden")return Reply(403);
            signedIn=true;
            return Reply(200);
        }
        if(Posts==1)
        {
            var first=body["nonce"];
            Require(Convert.FromBase64String(first).Length==16 && body.Count==2);
            if(mode is "fallback" or "modern-only-empty")return Reply(401);
            if(mode=="refused")return Data(new {error="sensitive"});
            if(mode=="bad-data"){var r=Reply(401);r.Headers.Add("X-NDM-Data","!!!");return r;}
            var salt=Convert.ToBase64String("0123456789abcdef"u8).TrimEnd('=');
            nonce=(mode=="bad-nonce"?"other":first)+"YWJj";
            message=$"login1=tester,nonce1={first};iter2=02,memcost2=32,nonce2={nonce},salt2={salt};login3=tester,nonce3={nonce}";
            return Data(new {salt,nonce,iter="02",memcost=mode=="bad-memory"?999999:32});
        }
        Require(body["nonce"]==nonce);
        if(Posts==2)
        {
            Require(body["proof"]==Proof(message!));
            if(mode=="no-signature")return Reply(401);
            if(mode=="bad-proof")return Data(new {e="sensitive"});
            signature=Convert.ToBase64String(Mac(Server,mode=="bad-signature"?"other":message!));
            return Data(new {signature});
        }
        Require(Posts==3 && body["signature-proof"]==Proof(message+";signature4="+signature));
        if(mode=="bad-final")return Data(new {e="sensitive"},200);
        signedIn=true;
        return Reply(200);
    }
}
