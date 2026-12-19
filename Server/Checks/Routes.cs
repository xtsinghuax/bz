using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using Beijiang.Common;
namespace Beijiang.Server
{
    static class Routes
    {
        static float F(string s)=>float.Parse(s,CultureInfo.InvariantCulture);
        static float Length(float x,float z)=>CampusWorld.Distance(x,z);
        public static int Check(CampusWorld map,string path)
        {
            int pass=0,count=0,crossings=0;
            string tr=Environment.GetEnvironmentVariable("BJ_TRACE_POINTS");
            using var trace=string.IsNullOrEmpty(tr)?null:new BinaryWriter(File.Create(tr));
            void Sample(Body body)
            {
                if(trace==null)return;
                trace.Write(count-1);trace.Write(body.x);trace.Write(body.y);trace.Write(body.z);
            }
            var report=new List<string>();
            var issues=new List<string>();
            for(int k=0;k<map.Places.Length;k++)
            {
                var p=map.Places[k];Body b=p.entry;
                report.Add($"@{k} {p.name} {b.x:F2} {b.z:F2} y={b.y:F3}  {map.Label(b)}");
                if(map.Obstructed(b.x,b.z,b.y)!=0)throw new Exception("spawn");
            }
            // A bridge must end at a classroom wall. Each flanking gallery remains open.
            int barriers=0;
            foreach(int i in new[]{22,28,29,30}) {
                var e=map.Places[i].entry;
                float f=map.Support(234.692f,-64.216f,e.y+1.47f,out int deckId);
                if(deckId<0||Math.Abs(f-e.y-1.16f)>.04f)issues.Add("FAIL landing "+i);
                if(map.Obstructed(234.692f,-65.74f,f)<=0)issues.Add("FAIL opening through classroom "+i);
                if(map.Obstructed(227.668f,-65.74f,f)!=0||map.Obstructed(236.615f,-65.74f,f)!=0)
                    issues.Add("FAIL gallery "+i);
                foreach(float x in new[]{233.34f,236.04f})
                    if(map.Obstructed(x,-59.532f,e.y)==0)issues.Add("FAIL bridge railing "+i);
                if(map.Sight(234.69f,f+1.12f,-64.55f,234.69f,f+1.12f,-66.82f))issues.Add("FAIL classroom visibility "+i);
                barriers++;
            }
            foreach(var o in map.Decks)if(!o.rail&&o.n>1&&o.x>229&&o.x<242&&o.z<-43&&o.z>-56.67)
                issues.Add("FAIL unexpected stair to Zhicheng side");
            report.Add($"Checked {barriers} bridge landings, classroom walls, aisles, rails, sight and end bay");
            foreach(float z in new[]{-76.61f,-130.82f})
                if(map.Obstructed(231.9f,z,8.35f)==0 || map.Sight(227.6f,9.85f,z,236.59f,9.85f,z))
                    issues.Add("FAIL unexpected wing passage "+z);
            if(map.Obstructed(240.4f,-104.1f,8.35f)==0 || map.Obstructed(192.6f,-94.49f,7.19f)==0)
                issues.Add("FAIL old passage not closed");
            if(!map.Sight(201f,8.81f,-71f,181.8f,8.81f,-71f))issues.Add("FAIL lab view");
            foreach(var d in map.Decks) if(d.n>1 && !d.rail &&
               ((d.x>248 && Math.Abs(d.z+103.25f)<2 && d.x<257) ||
               (d.x>222 && d.x<227 && (Math.Abs(d.z+76.61f)<2 || Math.Abs(d.z+130.82f)<2))))
                issues.Add("FAIL unexpected removed stair");
            foreach(float z in new[]{-88.4f,-119.8f,-133.3f,-72.2f})
                if(map.Obstructed(226.515f,z,8.35f)==0) issues.Add("FAIL missing wing fence "+z);
            for(int floor=1;floor<=4;floor++){
                float h=2.009f+3.81f*floor;
                foreach(float x in new[]{126.68f,138.81f})
                    if(map.Obstructed(x,-8.855f,h)==0)issues.Add("FAIL missing street guard "+x+" "+floor);
                if(map.Obstructed(126.68f,-35.695f,h)==0 || map.Obstructed(137.75f,-40.1f,h)==0)
                    issues.Add("FAIL missing yard guard "+floor);
            }
            if(map.Obstructed(122f,-20.48f,2.009f)==0)issues.Add("FAIL left opening");
            report.Add("Checked blocked former passages and removed stairs, laboratory sightline");
            foreach(var row in File.ReadLines(path))
            {
                if(string.IsNullOrWhiteSpace(row)||row.StartsWith("#"))continue;
                var pieces=row.Trim().Split('|');
                string title=pieces[0];
                var points=new List<(float x,float z)>();
                for(int i=3;i<pieces.Length;i+=2)points.Add((F(pieces[i]),F(pieces[i+1])));
                for(int dir=0;dir<2;dir++)
                {
                    if(dir==1)points.Reverse();
                    count++;
                    float from=F(pieces[dir+1]),to=F(pieces[2-dir]);
                    var p=points[0];
                    var b=new Body(p.x,from== -999?map.SpawnLevel(p.x,p.z):from,p.z);
                    float y0=b.y;Sample(b);
                    int blocked=map.Obstructed(b.x,b.z,b.y);
                    string why=blocked==0?"":"start "+map.Explain(blocked);
                    float metric=0;
                    for(int i=1;i<points.Count && why=="";i++)
                    {
                        var dest=points[i];
                        float total=Length(dest.x-b.x,dest.z-b.z);
                        metric+=total;
                        int limit=(int)(total/CampusWorld.Speed/CampusWorld.Dt)+16;
                        for(int tick=0;tick<limit;tick++)
                        {
                            float dx=dest.x-b.x,dz=dest.z-b.z;
                            float remaining=Length(dx,dz);
                            if(remaining<.01f)break;
                            var cmd=new Command(tick,0,Math.Min(1,remaining/(CampusWorld.Speed*CampusWorld.Dt)),(float)Math.Atan2(dx,-dz)/CampusWorld.Rad,0);
                            float sx=b.x,sz=b.z;
                            map.Step(ref b,cmd);crossings++;Sample(b);
                            if((Math.Abs(b.x-sx)+Math.Abs(b.z-sz)<.001f && b.grounded)||tick+1==limit)
                            {
                                var copy=b;int id=map.TestMove(ref copy,dx/remaining*.118f,dz/remaining*.118f);
                                float f=map.Support(sx+dx/remaining*.118f,sz+dz/remaining*.118f,b.y+CampusWorld.StepHeight,out int support);
                                why=map.Explain(id)+$" next={f:F2} {map.Label(b)}";
                                break;
                            }
                        }
                    }
                    if(why==""&&to!= -999&&Math.Abs(b.y-to)>.28f)why=$"exit expected {to:F2}";
                    string tag=$"{title} {(dir==0?">":"<")} ({b.x:F3},{b.z:F3}) {y0:F3}->{b.y:F3} ";
                    if(why!=""){issues.Add("FAIL "+tag+why);report.Add(issues[issues.Count-1]);}
                    else {pass++;report.Add("PASS "+tag+$"{metric:F1}m");}
                }
            }
            foreach(var a in issues)Console.WriteLine(a);
            string summary=$"Routes: {pass}/{count}, {crossings} ticks. Models: {map.Walls.Length} solids / {map.Decks.Length} supports and rails.";
            Console.WriteLine(summary);report.Add(summary);
            if(Environment.GetEnvironmentVariable("BJ_ROUTES_LOG") is string target)
                File.WriteAllLines(target,report);
            return count==pass&&issues.Count==0?0:2;
        }
    }
}
