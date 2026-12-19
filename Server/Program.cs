using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Net.WebSockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Beijiang.Server;
using Beijiang.Common;

var appFolder=AppContext.BaseDirectory;
var physics=File.ReadAllBytes(Path.Combine(appFolder,"Shared","campus.bin.gz"));
var world=new CampusWorld(physics);
var mapId=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(physics))[..16].ToLowerInvariant();
if(args.Contains("--routes"))return Routes.Check(world,Path.Combine(appFolder,"Checks","routes.dat"));
var directory=Directory.GetCurrentDirectory();
string Option(string key,string fallback)
{
    int index=Array.IndexOf(args,key);
    return index>=0&&index+1<args.Length?args[index+1]:fallback;
}
var configFile=Option("--settings",Path.Combine(directory,"settings.json"));
if(!File.Exists(configFile))configFile=Path.Combine(appFolder,"settings.json");
var settings=JsonSerializer.Deserialize<Options>(File.ReadAllText(configFile),new JsonSerializerOptions{PropertyNameCaseInsensitive=true});
if(settings==null)throw new InvalidDataException("Settings are required");
settings.Validate();
var root=Path.GetFullPath(Option("--root",Path.Combine(Path.GetDirectoryName(configFile),"..")));
string address=Option("--listen",Environment.GetEnvironmentVariable("BJ_LISTEN")??settings.listen);
bool cloud=Environment.GetEnvironmentVariable("BJ_CLOUD")=="1";
if(cloud)
{
    var raw=Environment.GetEnvironmentVariable("BJ_SITE_ORIGIN")??"";
    var origins=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach(var entry in raw.Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries))
    {
        if(!Uri.TryCreate(entry,UriKind.Absolute,out var uri) || uri.Scheme!="https"||uri.UserInfo.Length!=0||
           uri.Host.Length==0 || uri.Query.Length!=0 || uri.Fragment.Length!=0)
            throw new InvalidDataException("BJ_SITE_ORIGIN must contain trusted https page URLs");
        origins.Add(uri.GetLeftPart(UriPartial.Authority));
    }
    if(origins.Count==0)throw new InvalidDataException("Set BJ_SITE_ORIGIN to the GitHub Pages URL");
    settings.allowedOrigins=origins.ToArray();
    settings.serveClient=false;
    if(!int.TryParse(Environment.GetEnvironmentVariable("PORT")??"10000",out int port)||port<1||port>65535)
        throw new InvalidDataException("PORT must be a valid TCP port");
    address=Environment.GetEnvironmentVariable("BJ_LISTEN")??("http://0.0.0.0:"+port);
}
var builder=WebApplication.CreateBuilder(new WebApplicationOptions{Args=Array.Empty<string>(),ContentRootPath=directory});
builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(o=>{o.SingleLine=true;o.TimestampFormat="HH:mm:ss ";});
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.WebHost.UseKestrel(conf=>{
    conf.AddServerHeader=false;
    conf.Limits.MaxRequestBodySize=4096;
    conf.Limits.RequestHeadersTimeout=TimeSpan.FromSeconds(10);
    conf.Limits.MaxConcurrentUpgradedConnections=settings.maxPlayers*2+16;
});
builder.WebHost.UseUrls(address);
var app=builder.Build();
var rooms=new Hall(world,settings);
app.UseWebSockets(new WebSocketOptions{KeepAliveInterval=TimeSpan.FromSeconds(16)});
app.Use(async (ctx,next)=>{
    ctx.Response.Headers["X-Content-Type-Options"]="nosniff";
    ctx.Response.Headers["X-Beijiang-Protocol"]="3";
    ctx.Response.Headers["Referrer-Policy"]="no-referrer";
    ctx.Response.Headers["Cross-Origin-Resource-Policy"]="same-origin";
    if(ctx.Request.Path=="/api/status" || ctx.Request.Path=="/health")
    {
        string source=ctx.Request.Headers.Origin.ToString();
        if(source.Length!=0)
        {
            if(!AllowedOrigin(source,ctx.Request.Host.Value,settings)){ctx.Response.StatusCode=403;return;}
            ctx.Response.Headers["Access-Control-Allow-Origin"]=source;
            ctx.Response.Headers["Vary"]="Origin";
            ctx.Response.Headers["Cross-Origin-Resource-Policy"]="cross-origin";
            ctx.Response.Headers["Access-Control-Expose-Headers"]="X-Beijiang-Map";
        }
        ctx.Response.Headers["Cache-Control"]="no-store";
        ctx.Response.Headers["X-Beijiang-Map"]=mapId;
    }
    if(ctx.Request.Path=="/ws")
    {
        if(!ctx.WebSockets.IsWebSocketRequest){ctx.Response.StatusCode=426;return;}
        string origin=ctx.Request.Headers.Origin.ToString();
        if((cloud&&string.IsNullOrWhiteSpace(origin))||!AllowedOrigin(origin,ctx.Request.Host.Value,settings)){ctx.Response.StatusCode=403;return;}
        if(!rooms.TryAdmit()){ctx.Response.StatusCode=503;return;}
        try
        {
            using var sock=await ctx.WebSockets.AcceptWebSocketAsync();
            await rooms.Handle(sock,ctx.RequestAborted);
        }
        finally{rooms.ReleaseAdmission();}
        return;
    }
    await next(ctx);
});
app.MapGet("/api/status",()=>Results.Json(rooms.Status()));
app.MapGet("/health",()=>Results.Json(new{ok=true,protocol=Hall.Protocol}));
if(settings.serveClient)
{
    // Only the web distribution is addressable. No file server points at the project root.
    string[] atTop={"index.html","campus.css","campus.js","config.js","campus-icon.svg","cover.webp","cover.jpg","campus-map.svg","credits.txt","favicon.ico"};
    var approved=new Dictionary<string,string>(StringComparer.Ordinal);
    foreach(string name in atTop)approved[name]=Path.Combine(root,name);
    foreach(var dir in new[]{"Build","StreamingAssets","WebAssets"})
    {
        string child=Path.Combine(root,dir);
        if(!Directory.Exists(child))continue;
        var opts=new EnumerationOptions{RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.Hidden|FileAttributes.System,IgnoreInaccessible=true};
        foreach(var path in Directory.EnumerateFiles(child,"*",opts))
        {
            string ext=Path.GetExtension(path).ToLowerInvariant();
            if(ext is ".meta" or ".map" or ".log" or ".pdb" or ".cs" or ".ps1" or ".md")continue;
            approved[Path.GetRelativePath(root,path).Replace('\\','/')]=path;
        }
    }
    app.MapMethods("/{**pathname}",new[]{"GET","HEAD"},async (HttpContext ctx)=>{
        string name=(ctx.Request.Path.Value??"").TrimStart('/');
        if(name=="")name="index.html";
        if(!approved.TryGetValue(name,out var path)||!File.Exists(path))
        {
            ctx.Response.StatusCode=404;return;
        }
        bool cell=name.EndsWith(".cell",StringComparison.Ordinal);
        bool compressed=cell||name.EndsWith(".gz")||name.EndsWith(".unityweb");
        string underlying=name.EndsWith(".unityweb")?name[..^9]:name.EndsWith(".gz")?name[..^3]:name;
        ctx.Response.ContentType=Path.GetExtension(underlying).ToLowerInvariant() switch{
            ".html"=>"text/html; charset=utf-8",".css"=>"text/css; charset=utf-8",
            ".js" or ".mjs"=>"application/javascript; charset=utf-8",".json"=>"application/json; charset=utf-8",
            ".wasm"=>"application/wasm",".svg"=>"image/svg+xml",".webp"=>"image/webp",
            ".jpg"=>"image/jpeg",".ico"=>"image/x-icon",".png"=>"image/png",".txt"=>"text/plain; charset=utf-8",
            ".woff2"=>"font/woff2",_=>"application/octet-stream"};
        if(compressed)ctx.Response.Headers["Content-Encoding"]="gzip";
        var f=new FileInfo(path);
        string tag=$"\"{f.Length:x}-{f.LastWriteTimeUtc.Ticks:x}\"";
        ctx.Response.Headers["ETag"]=tag;
        ctx.Response.Headers["Cache-Control"]=cell&&ctx.Request.Query.ContainsKey("v")?"public,max-age=31536000,immutable":"no-cache";
        if(ctx.Request.Headers.IfNoneMatch.ToString()==tag){ctx.Response.StatusCode=304;return;}
        ctx.Response.ContentLength=f.Length;
        if(!HttpMethods.IsHead(ctx.Request.Method))await ctx.Response.SendFileAsync(path,ctx.RequestAborted);
    });
}
var done=app.Lifetime.ApplicationStopping;
var sim=rooms.Simulate(done);
Console.WriteLine("北江校园服务　"+address+"　/WebSocket /ws");
Console.WriteLine(settings.enableSparkRoom?"房间　漫游、星光互动":"房间　和平漫游");
if(!Console.IsInputRedirected && !args.Contains("--quiet"))rooms.ConsoleCommands(done);
await app.RunAsync();
await sim;
return 0;

static bool AllowedOrigin(string origin,string host,Options config)
{
    if(string.IsNullOrWhiteSpace(origin))return true; // native clients
    if(!Uri.TryCreate(origin,UriKind.Absolute,out var uri)||!(uri.Scheme=="http"||uri.Scheme=="https")||uri.UserInfo.Length!=0)return false;
    if(config.allowedOrigins.Length!=0)return config.allowedOrigins.Any(o=>string.Equals(o.TrimEnd('/'),origin.TrimEnd('/'),StringComparison.OrdinalIgnoreCase));
    return string.Equals(uri.Authority,host,StringComparison.OrdinalIgnoreCase);
}
