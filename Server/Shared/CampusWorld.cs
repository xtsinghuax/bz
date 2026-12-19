// Plain C# simulation. The Unity client and the Kestrel authority execute the same fixed-step code.
// Coordinates are metres. Increasing z faces the road. Unity presents (x,y,-z).
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
namespace Beijiang.Common
{
    public struct Body
    {
        public float x,y,z,yaw,pitch,vy;
        public bool grounded,moving,running;
        public int anchor;
        public Body(float X,float Y,float Z,float A=0,float P=0)
        {
            x=X; y=Y; z=Z; yaw=A; pitch=P; vy=0; grounded=true; moving=running=false; anchor=0;
        }
    }
    public struct Command
    {
        public int seq;
        public float strafe,forward,yaw,pitch;
        public bool sprint,jump;
        public Command(int number,float h,float v,float a,float p,bool speed=false,bool hop=false)
        {
            seq=number;strafe=h;forward=v;yaw=a;pitch=p;sprint=speed;jump=hop;
        }
    }
    public sealed class CampusWorld
    {
        public const float Radius=.242f,Height=1.733f,Eye=1.619f,StepHeight=.302f;
        public const float Speed=3.54f,RunSpeed=6.19f,Acceleration=18.9f,Impulse=5.58f,Dt=1f/30;
        public const float Rad=.017453292519943295f;
        public sealed class Destination { public string name; public Body entry; }
        public struct Obstacle
        {
            public float x,z,c,s,u,v,lo,hi;
            public bool circle;
        }
        public struct Surface
        {
            public float x,z,c,s,u,v,y,dy,cap;
            public int n,label;
            public bool walk,rail;
            public float At(float along)
            {
                if(dy==0)return y;
                float f=Clamp(.5f+.5f*along/u,0,1);
                return y+dy*(n<=0?f:(float)Math.Ceiling(f*n-.00001f)/n);
            }
        }
        sealed class Tile
        {
            public readonly List<int> walls=new List<int>(5),floors=new List<int>(4);
        }
        const float Size=6;
        readonly Tile[] grid;
        readonly int cols,rows,w,h;
        readonly float x0,z0,step,scale;
        readonly short[] ground;
        public readonly Obstacle[] Walls;
        public readonly Surface[] Decks;
        public readonly Destination[] Places;
        public readonly string[] Labels;
        public static float Clamp(float x,float a,float b)=>x<a?a:x>b?b:x;
        public static bool Finite(float x)=>!float.IsInfinity(x)&&!float.IsNaN(x);
        public static float Wrap(float a)=>a-(float)Math.Floor((a+180f)/360f)*360f;
        public static float Distance(float x,float z)=>(float)Math.Sqrt(x*x+z*z);
        static string StringAt(BinaryReader b)
        {
            int n=b.ReadInt32();
            if(n>8192 || n<0)throw new InvalidDataException("Text length");
            return Encoding.UTF8.GetString(b.ReadBytes(n));
        }
        public CampusWorld(byte[] blob)
        {
            using(var r=new BinaryReader(new GZipStream(new MemoryStream(blob,false),CompressionMode.Decompress)))
            {
                int version=r.ReadInt32();
                if(version!=0x324a424e&&version!=0x314a424e)throw new InvalidDataException("Data revision");
                w=r.ReadInt32();h=r.ReadInt32();
                x0=r.ReadSingle();z0=r.ReadSingle();step=r.ReadSingle();scale=1/step;
                cols=(int)(w*step/Size)+2;rows=(int)(h*step/Size)+2;
                grid=new Tile[rows*cols];
                ground=new short[checked(w*h)];
                byte[] buf=new byte[2*w];
                for(int j=0;j<h;j++)
                {
                    int off=0;
                    while(off<buf.Length){int n=r.Read(buf,off,buf.Length-off);if(n<1)throw new EndOfStreamException();off+=n;}
                    Buffer.BlockCopy(buf,0,ground,j*w*2,buf.Length);
                    for(int i=j*w+1,e=(j+1)*w;i<e;i++)ground[i]=unchecked((short)(ground[i]+ground[i-1]));
                }
                Labels=new string[r.ReadInt32()];
                for(int i=0;i<Labels.Length;i++)Labels[i]=StringAt(r);
                Walls=new Obstacle[r.ReadInt32()];Decks=new Surface[r.ReadInt32()];
                for(int k=0;k<Walls.Length;k++)
                {
                    var o=new Obstacle{x=r.ReadSingle(),z=r.ReadSingle(),c=r.ReadSingle(),s=r.ReadSingle(),u=r.ReadSingle(),v=r.ReadSingle(),lo=r.ReadSingle(),hi=r.ReadSingle(),circle=r.ReadInt32()!=0};
                    Walls[k]=o;
                    Register(o.x,o.z,o.c,o.s,o.u,o.v,k,false);
                }
                for(int i=0;i<Decks.Length;i++)
                {
                    var o=new Surface{x=r.ReadSingle(),z=r.ReadSingle(),c=r.ReadSingle(),s=r.ReadSingle(),u=r.ReadSingle(),v=r.ReadSingle(),y=r.ReadSingle(),dy=r.ReadSingle(),cap=r.ReadSingle(),n=r.ReadInt32(),label=r.ReadInt32()};
                    int flags=r.ReadInt32();o.walk=(flags&1)!=0;o.rail=(flags&2)!=0;
                    Decks[i]=o;
                    Register(o.x,o.z,o.c,o.s,o.u,o.v,i,true);
                }
                Places=new Destination[r.ReadInt32()];
                for(int i=0;i<Places.Length;i++)
                {
                    var p=Places[i]=new Destination{name=StringAt(r)};
                    float x=r.ReadSingle(),z=r.ReadSingle(),yaw=r.ReadSingle(),pitch=r.ReadSingle();
                    float expected=version==0x324a424e?r.ReadSingle():-999f;
                    if(expected>-900)
                    {
                        float y=Support(x,z,expected+.14f,out int deck);
                        if(deck<0||Math.Abs(y-expected)>.14f||Obstructed(x,z,y,Height+.12f,Radius+.09f)!=0)
                            throw new InvalidDataException("Unsupported floor at "+p.name);
                        p.entry=new Body(x,y,z,Wrap(yaw),pitch);
                    }
                    else p.entry=FindEntry(x,z,yaw,pitch);
                    p.entry.anchor=i;
                }
            }
        }
        void Register(float x,float z,float c,float s,float u,float v,int index,bool deck)
        {
            float dx=Math.Abs(c*u)+Math.Abs(s*v)+.6f,dz=Math.Abs(c*v)+Math.Abs(s*u)+.6f;
            int a=Math.Max(0,(int)((x-x0-dx)/Size)),b=Math.Min(cols-1,(int)((x-x0+dx)/Size));
            int d=Math.Max(0,(int)((z-z0-dz)/Size)),e=Math.Min(rows-1,(int)((z-z0+dz)/Size));
            for(int j=d;j<=e;j++)for(int i=a;i<=b;i++)
            {
                int id=j*cols+i;
                Tile t=grid[id]??(grid[id]=new Tile());
                if(deck)t.floors.Add(index);else t.walls.Add(index);
            }
        }
        Tile Cell(float x,float z)
        {
            int i=(int)((x-x0)/Size),j=(int)((z-z0)/Size);
            return (uint)i<(uint)cols && (uint)j<(uint)rows?grid[j*cols+i]:null;
        }
        public bool Inside(float x,float z)=>x>x0+1.75f && z>z0+1.75f && x<x0+(w-1)*step-1.75f && z<25.36f;
        public float Ground(float x,float z)
        {
            float a=Clamp((x-x0)*scale,0,w-1.01f),b=Clamp((z-z0)*scale,0,h-1.01f);
            int i=(int)a,j=(int)b,q=i+j*w;
            a-=i;b-=j;
            float h0=ground[q]+a*(ground[q+1]-ground[q]),h1=ground[q+w]+a*(ground[q+w+1]-ground[q+w]);
            return .001f*(h0+(h1-h0)*b)+.026f;
        }
        static bool Within(Surface o,float x,float z,float pad,out float u)
        {
            float dx=x-o.x,dz=z-o.z;
            u=dx*o.c-dz*o.s;
            return Math.Abs(u)<=o.u+pad&&Math.Abs(dx*o.s+dz*o.c)<=o.v+pad;
        }
        static bool Contains(Obstacle o,float x,float z,float radius)
        {
            float dx=x-o.x,dz=z-o.z;
            if(o.circle)return dx*dx+dz*dz<(o.u+radius)*(o.u+radius);
            float a=Math.Abs(dx*o.c-dz*o.s)-o.u;
            if(a>=radius)return false;
            float b=Math.Abs(dx*o.s+dz*o.c)-o.v;
            if(b>=radius)return false;
            return a<=0||b<=0||a*a+b*b<radius*radius;
        }
        // Prefer authored treads over the draped landscape, especially on terraces
        // where the underside of the staircase and the terrain occupy the same horizontal cell.
        public float Support(float x,float z,float ceiling,out int index)
        {
            Tile t=Cell(x,z);
            index=-1;float floor=Ground(x,z),top=-9999f,overrideY=-9999f;
            int anchored=-1;
            if(t!=null)foreach(int id in t.floors)
            {
                var o=Decks[id];
                if(o.rail||!Within(o,x,z,.012f,out float u))continue;
                float s=o.At(u);
                if(o.walk && s<=ceiling && s>overrideY){overrideY=s;anchored=id;}
                if(s<=ceiling && s>top){top=s;index=id;}
            }
            if(anchored>=0 && (floor-overrideY<1.75f || Decks[anchored].dy!=0))floor=overrideY;
            if(top>-9000 && (top>=floor-.075f || floor>ceiling&&top>=ceiling-StepHeight-.06f))return top;
            index=-1;return floor;
        }
        public string Label(Body b)
        {
            float h=Support(b.x,b.z,b.y+.28f,out int id);
            return id>=0&&Math.Abs(b.y-h)<1.34f?Labels[Decks[id].label]:"";
        }
        // Positive collision codes are solid forms. Negative ones are rails and slab undersides.
        public int Obstructed(float x,float z,float bottom,float height=Height,float radius=Radius)
        {
            if(!Inside(x,z))return int.MaxValue;
            Tile t=Cell(x,z);if(t==null)return 0;
            float top=bottom+height;
            foreach(int id in t.walls)
            {
                var o=Walls[id];
                if(o.hi<=bottom+.108f||o.lo>=top-.011f)continue;
                if(Contains(o,x,z,radius))return id+1;
            }
            foreach(int id in t.floors)
            {
                var o=Decks[id];
                float r=o.rail?radius:Math.Min(radius,.078f);
                if(!Within(o,x,z,r,out float u))continue;
                float y=o.At(u);
                if(o.rail)
                {
                    if(y<top-.055f && bottom<y+o.cap-.015f)return -(id+1);
                }
                else if(y>bottom+StepHeight+.002f && y-.212f<top-.011f)return -(id+1);
            }
            return 0;
        }
        public float SpawnLevel(float x,float z)
        {
            float baseY=Ground(x,z);
            Tile t=Cell(x,z);
            float best=baseY,delta=2.41f;
            if(t!=null)foreach(int id in t.floors)
            {
                var s=Decks[id];
                if(s.rail||!s.walk||!Within(s,x,z,.01f,out float u))continue;
                float y=s.At(u),d=Math.Abs(y-baseY);
                if(d<delta){best=y;delta=d;}
            }
            return best;
        }
        public Body FindEntry(float x,float z,float yaw,float pitch)
        {
            for(int n=0;n<1500;n++)
            {
                float a=2.39996323f*n,r=.191f*(float)Math.Sqrt(n);
                float px=x+(float)Math.Cos(a)*r,pz=z+(float)Math.Sin(a)*r;
                float y=SpawnLevel(px,pz);
                if(Obstructed(px,pz,y,Height+.08f,Radius+.118f)!=0)continue;
                if(Math.Abs(Ground(px+.32f,pz)-Ground(px-.32f,pz))>.43f||Math.Abs(Ground(px,pz+.32f)-Ground(px,pz-.32f))>.43f)continue;
                return new Body(px,y,pz,Wrap(yaw),pitch);
            }
            throw new InvalidDataException("No valid entry at "+x+","+z);
        }
        public Body Spawn(int slot=0,int place=0)
        {
            if((uint)place>=Places.Length)place=0;
            Body b=Places[place].entry;
            if(slot==0||place!=0)return b;
            int q=slot%24;
            float side=(q%3==0?0:q%3==1?-1:1)*1.61f,behind=(q/3)*1.46f;
            float c=(float)Math.Cos(b.yaw*Rad),s=(float)Math.Sin(b.yaw*Rad);
            b=FindEntry(b.x+side*c-behind*s,b.z+side*s+behind*c,b.yaw,b.pitch);
            b.anchor=place;
            return b;
        }
        public string Explain(int id)
        {
            if(id==int.MaxValue)return "edge";
            if(id>0){var o=Walls[id-1];return $"wall#{id} ({o.x:F2},{o.z:F2}) {o.u*2:F2}x{o.v*2:F2} y={o.lo:F2}..{o.hi:F2}";}
            if(id<0){var o=Decks[-id-1];return $"{(o.rail?"rail":"slab")}#{-id} {Labels[o.label]} ({o.x:F2},{o.z:F2}) {o.u*2:F2}x{o.v*2:F2} y={o.y:F2}+{o.dy:F2}";}
            return "clear";
        }
        public bool Sight(float x,float y,float z,float X,float Y,float Z)
        {
            float dx=X-x,dz=Z-z,dy=Y-y;
            int n=(int)(Distance(dx,dz)/.048f)+1;
            for(int k=1;k<n;k++)
            {
                float f=(float)k/n,px=x+f*dx,pz=z+f*dz,py=y+f*dy;
                if(py<Ground(px,pz)-.15f || Obstructed(px,pz,py-.067f,.131f,.035f)!=0)return false;
                var cell=Cell(px,pz);
                if(cell!=null)foreach(int id in cell.floors)
                {
                    var o=Decks[id];
                    if(o.rail || !Within(o,px,pz,.016f,out float a))continue;
                    float cy=o.At(a);
                    if(py<=cy+.074f&&py>cy-.238f)return false;
                }
            }
            return true;
        }
        public int TestMove(ref Body b,float dx,float dz)
        {
            float x=b.x+dx,z=b.z+dz;
            float up=b.grounded?StepHeight:.035f;
            float floor=Support(x,z,b.y+up,out _);
            if(floor>b.y+up+.002f)return int.MaxValue;
            float y=b.y;
            if(b.grounded&&floor>=b.y-.374f)y=floor;
            else if(floor>b.y)y=floor;
            int id=Obstructed(x,z,y);
            if(id!=0)return id;
            b.x=x;b.y=y;b.z=z;
            if(floor<y-.011f)b.grounded=false;
            return 0;
        }
        public void Step(ref Body b,Command cmd)
        {
            b.yaw=Wrap(cmd.yaw);b.pitch=Clamp(cmd.pitch,-84,84);
            if(b.grounded && cmd.jump)
            {
                b.vy=Impulse;b.grounded=false;
            }
            float x=cmd.strafe,f=cmd.forward,mag=Distance(x,f);
            float oldX=b.x,oldZ=b.z;
            if(mag>.001f)
            {
                float seconds=Dt*(cmd.sprint?RunSpeed:Speed)/Math.Max(1,mag);
                float s=(float)Math.Sin(b.yaw*Rad),c=(float)Math.Cos(b.yaw*Rad);
                float dx=(x*c+f*s)*seconds,dz=(x*s-f*c)*seconds;
                int n=(int)Math.Ceiling(seconds/.079f);
                dx/=n;dz/=n;
                for(int k=0;k<n;k++)
                {
                    if(TestMove(ref b,dx,dz)==0)continue;
                    if(Math.Abs(dx)>1e-6f)TestMove(ref b,dx,0);
                    if(Math.Abs(dz)>1e-6f)TestMove(ref b,0,dz);
                }
            }
            if(!b.grounded)
            {
                float floor=Support(b.x,b.z,b.y+.035f,out _);
                b.vy=Math.Max(-27f,b.vy-Acceleration*Dt);
                float next=b.y+b.vy*Dt;
                if(next<=floor && b.vy<=0){b.y=floor;b.vy=0;b.grounded=true;}
                else if(b.vy>0 && Obstructed(b.x,b.z,next)!=0)b.vy=0;
                else b.y=next;
            }
            b.moving=Math.Abs(b.x-oldX)+Math.Abs(b.z-oldZ)>.001f;
            b.running=b.moving&&cmd.sprint;
            if(!Finite(b.x)||!Finite(b.y)||!Finite(b.z)||b.y< -11||b.y>69||!Inside(b.x,b.z))
                b=Spawn(0,b.anchor);
        }
    }
}
