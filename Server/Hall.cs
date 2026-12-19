using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Globalization;
using System.Collections.Generic;
using System.Net.WebSockets;
using System.Diagnostics;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Beijiang.Common;

namespace Beijiang.Server
{
    public sealed class Options
    {
        public string listen {get;set;}="http://127.0.0.1:18761";
        public string[] allowedOrigins {get;set;}=Array.Empty<string>();
        public int maxPlayers {get;set;}=24;
        public int chatCharacters {get;set;}=128;
        public bool enableSparkRoom {get;set;}=true;
        public bool serveClient {get;set;}=true;
        public float protectSeconds {get;set;}=4;
        public float respawnSeconds {get;set;}=3.2f;
        public string[] disabledNames {get;set;}=Array.Empty<string>();
        public string[] mutedNames {get;set;}=Array.Empty<string>();
        public string[] blockedWords {get;set;}=Array.Empty<string>();
        public void Validate()
        {
            maxPlayers=Math.Clamp(maxPlayers,2,64);
            chatCharacters=Math.Clamp(chatCharacters,16,200);
            protectSeconds=Math.Clamp(protectSeconds,1.5f,12);
            respawnSeconds=Math.Clamp(respawnSeconds,1.5f,9);
            allowedOrigins??=Array.Empty<string>();disabledNames??=Array.Empty<string>();
            mutedNames??=Array.Empty<string>();blockedWords??=Array.Empty<string>();
        }
    }
    public sealed class Hall
    {
        public const int Protocol=3;
        const int Sparks=3;
        const int MaxInput=2048;
        const long Cooldown=875;
        readonly Options cfg;
        readonly CampusWorld world;
        readonly object gate=new object();
        readonly Dictionary<int,Peer> users=new Dictionary<int,Peer>();
        int nextId,admitted;
        long tick;
        static long Now=>Environment.TickCount64;
        public Hall(CampusWorld map,Options options){world=map;cfg=options;}
        sealed class Peer
        {
            public int id,seat,hp=Sparks,ping,ack,seen,warpNo,invalid,flood;
            public long active=Now,sentPing,protect,revive,cool,travel,epoch=Now,chatAt,requestAt;
            public string name,room;
            public bool muted;
            public Body body;
            public CancellationTokenSource close;
            public readonly Channel<byte[]> tx=Channel.CreateBounded<byte[]>(new BoundedChannelOptions(60){SingleReader=true,SingleWriter=false});
            public readonly Queue<Command> commands=new Queue<Command>();
            public readonly Queue<long> messages=new Queue<long>();
            public void Send(byte[] data)
            {
                if(!tx.Writer.TryWrite(data))close.Cancel();
            }
            public void Note(string text)=>Send(Encode(new {t="note",text}));
        }
        static byte[] Encode(object value)=>JsonSerializer.SerializeToUtf8Bytes(value);
        public bool TryAdmit()
        {
            if(Interlocked.Increment(ref admitted)<=cfg.maxPlayers+6)return true;
            Interlocked.Decrement(ref admitted);return false;
        }
        public void ReleaseAdmission()=>Interlocked.Decrement(ref admitted);
        public object Status()
        {
            lock(gate)return new{protocol=Protocol,online=users.Count,walk=users.Values.Count(q=>q.room=="walk"),
                spark=users.Values.Count(q=>q.room=="spark"),sparkEnabled=cfg.enableSparkRoom,max=cfg.maxPlayers,limit=cfg.chatCharacters};
        }
        static string Clean(string raw,int max,bool alias)
        {
            if(string.IsNullOrWhiteSpace(raw))return "";
            var buf=new StringBuilder();int count=0;
            foreach(var r in raw.Normalize(NormalizationForm.FormKC).EnumerateRunes())
            {
                var k=Rune.GetUnicodeCategory(r);
                if(k==UnicodeCategory.Control||k==UnicodeCategory.Format||k==UnicodeCategory.OtherNotAssigned||
                    k==UnicodeCategory.PrivateUse||k==UnicodeCategory.LineSeparator||k==UnicodeCategory.ParagraphSeparator)continue;
                if(r.Value is 60 or 62 or 38 or 96)continue;
                if(alias&&!(Rune.IsLetterOrDigit(r)||r.Value is 95 or 45 or 183 or 32))continue;
                if(count>=max)break;
                if(Rune.IsWhiteSpace(r)&&(count==0||buf[buf.Length-1]==' '))continue;
                buf.Append(r.ToString());count++;
            }
            return buf.ToString().Trim();
        }
        bool Disallowed(string text)=>cfg.blockedWords.Any(word=>!string.IsNullOrWhiteSpace(word)&&text.Contains(word,StringComparison.OrdinalIgnoreCase));
        void Broadcast(string room,object item)
        {
            var data=Encode(item);
            foreach(var p in users.Values)if(p.room==room)p.Send(data);
        }
        static float Q(float x)=>MathF.Round(x,3);
        static float TimeLeft(long until,long now)=>Math.Max(0,until-now)/1000f;
        object Snapshot(Peer p,long now)=>new {
            id=p.id,name=p.name,x=Q(p.body.x),y=Q(p.body.y),z=Q(p.body.z),yaw=Q(p.body.yaw),pitch=Q(p.body.pitch),vy=Q(p.body.vy),
            motion=(p.body.moving?1:0)|(p.body.running?2:0)|(p.body.grounded?4:0),
            ack=p.ack,hp=p.hp,ping=p.ping,shield=TimeLeft(p.protect,now),dead=TimeLeft(p.revive,now),cool=TimeLeft(p.cool,now),
            warp=p.warpNo,place=p.body.anchor
        };
        void Frame(string room,long now)
        {
            var players=users.Values.Where(p=>p.room==room).Select(p=>Snapshot(p,now)).ToArray();
            if(players.Length!=0)Broadcast(room,new{t="frame",tick,players});
        }
        void Place(Peer p,int destination,bool initial=false)
        {
            p.commands.Clear();p.ack=p.seen;
            p.body=world.Spawn(destination==0?p.seat:0,destination);
            p.hp=Sparks;p.revive=0;p.protect=Now+(long)(cfg.protectSeconds*1000);
            p.cool=0;p.warpNo++;
            if(!initial)Broadcast(p.room,new{t="spawn",id=p.id,place=destination});
        }
        string Join(Peer p,JsonElement data)
        {
            if(p.id!=0)return "连接已建立";
            if(Int(data,"protocol")!=Protocol)return "客户端版本和房间不匹配，请刷新页面";
            if(users.Count>=cfg.maxPlayers)return "当前人数已满，请稍后再试";
            string name=Clean(Str(data,"name"),14,true);
            if(name.Length==0||Disallowed(name)||cfg.disabledNames.Contains(name,StringComparer.OrdinalIgnoreCase))return "请换一个昵称进入校园";
            string room=Str(data,"room")=="spark"?"spark":"walk";
            if(room=="spark"&&!cfg.enableSparkRoom)return "互动房间已关闭，请切换到和平漫游";
            if(users.Values.Any(c=>c.room==room&&c.name.Equals(name,StringComparison.OrdinalIgnoreCase)))return "这个昵称已在房间里使用，请换一个";
            p.id=++nextId;p.name=name;p.room=room;
            p.muted=cfg.mutedNames.Contains(name,StringComparer.OrdinalIgnoreCase);
            p.seat=Enumerable.Range(0,cfg.maxPlayers).First(s=>!users.Values.Any(c=>c.room==room&&c.seat==s));
            Place(p,0,true);users.Add(p.id,p);
            p.Send(Encode(new{t="hello",id=p.id,name=p.name,room=p.room,protocol=Protocol,tickRate=30,limit=cfg.chatCharacters,me=Snapshot(p,Now)}));
            Broadcast(room,new{t="join",id=p.id,name=p.name});
            Frame(room,Now);
            return null;
        }
        void Attack(Peer p,long now)
        {
            if(p.room!="spark"||p.revive!=0||now<p.cool||now<p.protect)return;
            p.cool=now+Cooldown;
            // A short-range, non-directional glimmer. Only the nearest visible
            // avatar on the same deck can receive it. No target, force or damage is accepted on the wire.
            float d=2.79f;Peer hit=null;
            foreach(var q in users.Values)
            {
                if(q==p||q.room!=p.room||q.revive!=0||now<q.protect)continue;
                float dy=Math.Abs(q.body.y-p.body.y);
                if(dy>1.49f)continue;
                float dist=CampusWorld.Distance(q.body.x-p.body.x,q.body.z-p.body.z);
                if(dist>=d||dist*dist+dy*dy>2.79f*2.79f)continue;
                if(!world.Sight(p.body.x,p.body.y+1.126f,p.body.z,q.body.x,q.body.y+1.126f,q.body.z))continue;
                d=dist;hit=q;
            }
            if(hit!=null && --hit.hp<=0)
            {
                hit.hp=0;hit.revive=now+(long)(cfg.respawnSeconds*1000);
                hit.body.moving=false;hit.body.running=false;hit.commands.Clear();hit.ack=hit.seen;
            }
            Broadcast(p.room,new{t="pulse",id=p.id,target=hit?.id??0,hp=hit?.hp??-1,cool=Cooldown*.001f});
            Frame(p.room,now);
        }
        void Chat(Peer p,string raw,long now)
        {
            if(p.muted){p.Note("当前已禁言");return;}
            while(p.messages.Count>0 && now-p.messages.Peek()>=10000)p.messages.Dequeue();
            if(p.messages.Count>=5||now-p.chatAt<560){if(now-p.requestAt>2300){p.Note("发言过快，请稍后再发");p.requestAt=now;}return;}
            if(raw.Length>cfg.chatCharacters*2 || raw.EnumerateRunes().Count()>cfg.chatCharacters)
            {p.Note($"消息最多 {cfg.chatCharacters} 字");return;}
            string text=Clean(raw,cfg.chatCharacters,false);
            if(text.Length==0)return;
            if(Disallowed(text)){p.Note("这条消息未通过房间的词语过滤");return;}
            p.messages.Enqueue(now);p.chatAt=now;
            Broadcast(p.room,new{t="say",id=p.id,name=p.name,text});
        }
        static string Str(JsonElement e,string key)=>e.TryGetProperty(key,out var q)&&q.ValueKind==JsonValueKind.String?q.GetString():"";
        static int Int(JsonElement e,string key)=>e.TryGetProperty(key,out var q)&&q.ValueKind==JsonValueKind.Number&&q.TryGetInt32(out var n)?n:0;
        static float Float(JsonElement e,string key)=>e.TryGetProperty(key,out var q)&&q.ValueKind==JsonValueKind.Number&&q.TryGetSingle(out var f)&&float.IsFinite(f)?f:float.NaN;
        static bool Bit(JsonElement e,string key)=>e.TryGetProperty(key,out var q)&&q.ValueKind==JsonValueKind.True;
        void Action(Peer p,JsonElement e)
        {
            long now=Now;p.active=now;
            if(now-p.epoch>=1000){p.epoch=now;p.flood=0;}
            if(++p.flood>85){p.close.Cancel();return;}
            switch(Str(e,"t"))
            {
                case "in":
                    int seq=Int(e,"seq");
                    float a=Float(e,"a"),f=Float(e,"f"),yaw=Float(e,"yaw"),pitch=Float(e,"pitch");
                    if(seq<=p.seen||seq>p.seen+750||!float.IsFinite(a+f+yaw+pitch)||
                        Math.Abs(a)>1.001f||Math.Abs(f)>1.001f||Math.Abs(yaw)>720||Math.Abs(pitch)>88)
                    {if(++p.invalid>=12)p.close.Cancel();return;}
                    p.seen=seq;
                    if(p.revive!=0){p.ack=seq;return;}
                    // At most one fixed-duration move is consumed per server tick.
                    if(p.commands.Count>=8)p.ack=p.commands.Dequeue().seq;
                    p.commands.Enqueue(new Command(seq,a,f,yaw,pitch,Bit(e,"run"),Bit(e,"jump")));
                    break;
                case "halt":p.commands.Clear();p.ack=p.seen;p.body.moving=false;p.body.running=false;break;
                case "say":Chat(p,Str(e,"text"),now);break;
                case "pulse":Attack(p,now);break;
                case "travel":
                    int place=Int(e,"place");
                    if(p.room!="walk"||p.revive!=0||place<0||place>=world.Places.Length||now<p.travel)break;
                    p.travel=now+2300;Place(p,place);Frame(p.room,now);break;
                case "home":
                    if(p.revive!=0||now<p.travel)break;
                    if(p.room=="spark"&&p.hp<Sparks){p.Note("互动过程中暂时不能返回校门");break;}
                    p.travel=now+(p.room=="walk"?2800:30000);
                    Place(p,0);Frame(p.room,now);break;
                case "pong":
                    if(p.sentPing!=0 && Int(e,"n")==(int)(p.sentPing&0x7fffffff))
                    {
                        int sample=(int)Math.Clamp(now-p.sentPing,1,9999);
                        p.ping=p.ping==0?sample:(p.ping*2+sample)/3;p.sentPing=0;
                    }
                    break;
                default:if(++p.invalid>=12)p.close.Cancel();break;
            }
        }
        public async Task Simulate(CancellationToken token)
        {
            using var timer=new PeriodicTimer(TimeSpan.FromTicks(TimeSpan.TicksPerSecond/30));
            try
            {
                while(await timer.WaitForNextTickAsync(token))
                {
                    lock(gate)
                    {
                        tick++;if(users.Count==0)continue;
                        long now=Now;
                        foreach(Peer p in users.Values)
                        {
                            if(now-p.active>35000){p.close.Cancel();continue;}
                            if(tick%60==1)
                            {
                                p.sentPing=now;p.Send(Encode(new{t="ping",n=(int)(now&0x7fffffff)}));
                            }
                            if(p.revive!=0)
                            {
                                if(now>=p.revive)Place(p,0);
                                continue;
                            }
                            Command c;
                            if(p.commands.Count!=0){c=p.commands.Dequeue();p.ack=c.seq;}
                            else c=new Command(p.ack,0,0,p.body.yaw,p.body.pitch);
                            world.Step(ref p.body,c);
                        }
                        if((tick&1)==0){Frame("walk",now);Frame("spark",now);}
                    }
                }
            }
            catch(OperationCanceledException)when(token.IsCancellationRequested){}
        }
        static async Task Pump(Peer p,WebSocket socket,CancellationToken token)
        {
            try
            {
                await foreach(var data in p.tx.Reader.ReadAllAsync(token))
                    await socket.SendAsync(new ArraySegment<byte>(data),WebSocketMessageType.Text,true,token);
            }
            catch(OperationCanceledException){}
            catch(WebSocketException){p.close.Cancel();}
            catch(ObjectDisposedException){}
        }
        public async Task Handle(WebSocket socket,CancellationToken ct)
        {
            using var linked=CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(TimeSpan.FromSeconds(10));
            var p=new Peer{close=linked};
            var token=linked.Token;
            var output=Pump(p,socket,token);
            var buffer=new byte[MaxInput];
            try
            {
                while(socket.State==WebSocketState.Open&&!token.IsCancellationRequested)
                {
                    int count=0;WebSocketReceiveResult chunk;
                    do
                    {
                        if(count>=buffer.Length)return;
                        chunk=await socket.ReceiveAsync(new ArraySegment<byte>(buffer,count,buffer.Length-count),token);
                        if(chunk.MessageType!=WebSocketMessageType.Text)return;
                        count+=chunk.Count;
                    }while(!chunk.EndOfMessage);
                    using var doc=JsonDocument.Parse(new ReadOnlyMemory<byte>(buffer,0,count),new JsonDocumentOptions{MaxDepth=6});
                    var e=doc.RootElement;
                    if(e.ValueKind!=JsonValueKind.Object)return;
                    lock(gate)
                    {
                        if(p.id!=0)Action(p,e);
                        else
                        {
                            if(Str(e,"t")!="join")return;
                            string reason=Join(p,e);
                            if(reason!=null){p.Send(Encode(new{t="reject",text=reason}));return;}
                            linked.CancelAfter(Timeout.InfiniteTimeSpan);
                        }
                    }
                }
            }
            catch(Exception ex)when(ex is OperationCanceledException or WebSocketException or JsonException or InvalidOperationException or ArgumentException){}
            finally
            {
                lock(gate)
                {
                    if(users.Remove(p.id))
                    {
                        Broadcast(p.room,new{t="leave",id=p.id,name=p.name});Frame(p.room,Now);
                    }
                }
                p.tx.Writer.TryComplete();linked.CancelAfter(1500);
                try{await output;}catch(OperationCanceledException){}
                if(socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                    try{await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure,"End",token);}catch(Exception ex)when(ex is OperationCanceledException or WebSocketException or ObjectDisposedException){}
            }
        }
        public void ConsoleCommands(CancellationToken token)
        {
            _=Task.Run(()=>{
                Console.WriteLine("管理命令  list / mute ID / unmute ID / kick ID");
                while(!token.IsCancellationRequested)
                {
                    string line=Console.ReadLine();if(line==null)return;
                    var args=line.Trim().Split(' ',StringSplitOptions.RemoveEmptyEntries);
                    lock(gate)
                    {
                        if(line=="list")foreach(var p in users.Values)Console.WriteLine($"{p.id}  {p.room}  {p.name}  {p.ping} ms");
                        if(args.Length!=2||!int.TryParse(args[1],out int id)||!users.TryGetValue(id,out Peer u))continue;
                        if(args[0]=="mute"||args[0]=="unmute"){u.muted=args[0]=="mute";u.Note(u.muted?"管理员已暂停你的发言":"已恢复发言");}
                        if(args[0]=="kick")u.close.Cancel();
                    }
                }
            },token);
        }
    }
}
