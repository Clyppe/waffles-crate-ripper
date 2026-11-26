using System.Text.Json;
using System.Security.Cryptography;
using Waffles.CrateRipper;
using P=Waffles.CrateRipper.MapGeometryBoundsPolicy;
var checks=new List<string>();
void Check(bool value,string name){if(!value)throw new Exception("FAILED: "+name);checks.Add(name);}
bool Needs(float c,float e,float min,float max)=>P.NeedsRepair(c,0,0,e,1,1,min,-1,-1,max,1,1);
Check(Needs(0,0,10,11),"zero bounds excluding distant finite geometry need repair");
Check(Needs(0,1,-1,3),"one omitted positive endpoint needs repair");
Check(Needs(0,1,-3,1),"one omitted negative endpoint needs repair");
Check(!Needs(0,1,-1,1),"exact existing bounds remain untouched");
Check(!Needs(0,100,-1,1),"intentionally expanded containing bounds remain untouched");
Check(!Needs(0,1000000000,-100000,100000),"legitimate very long expanded bounds are not called corrupt");
Check(!Needs(100000,.1f,100000-.1f,100000+.1f),"large-coordinate float endpoint arithmetic is compared in native precision");
Check(!Needs(float.MaxValue,float.MaxValue,1,float.MaxValue),"containing expanded bounds with overflowing derived endpoint remain unchanged");
Check(!Needs(0,float.MaxValue,-float.MaxValue,float.MaxValue),"entire finite float coordinate range is legitimate containing geometry");
Check(Needs(float.NaN,1,-1,1),"NaN bounds can be repaired from finite geometry");
Check(Needs(float.PositiveInfinity,1,-1,1),"infinite bounds center can be repaired from finite geometry");
Check(Needs(0,float.PositiveInfinity,-1,1),"infinite stored extents do not prevent finite replacement");
Check(Needs(0,-1,-1,1),"invalid negative extents need correction");
Check(!Needs(0,1,float.NaN,1),"nonfinite geometry is rejected instead of generating invented bounds");
Check(!Needs(0,1,-1,float.PositiveInfinity),"infinite geometry is rejected instead of clamped");
Check(!Needs(0,1,2,1),"reversed raw geometry endpoints are not repaired");
Check(!Needs(0,1,-1,1.000005f),"subtolerance endpoint noise does not repeatedly regenerate meshes");
Check(Needs(0,1,-1,1.0001f),"a real endpoint omission beyond tolerance remains detected");
Check(!P.NeedsRepair(0,0,0,1,1,1,-1,-1,-1,1,1,1),"all three matching dimensions remain unchanged");
Check(P.NeedsRepair(0,0,0,1,1,1,-1,-1,-1,1,2,1),"missing vertical extent is detected");
Check(P.NeedsRepair(0,0,0,1,1,1,-1,-1,-1,1,1,2),"missing depth extent is detected");
var ranges=new List<(float min,float max)>{(10,11),(100000,100000.0078125f),(-100000.0078125f,-100000),
(float.MaxValue/2,float.MaxValue),(-float.MaxValue,float.MaxValue),(-float.Epsilon,float.Epsilon),(0,float.Epsilon),(3,3)};
foreach(var r in ranges)
{
 float c=P.Midpoint(r.min,r.max),e=P.EnclosingExtent(r.min,r.max,c);
 Check(P.Finite(c)&&P.Finite(e),"finite computed bounds for "+r);
 Check((double)c-e<=r.min&&(double)c+e>=r.max,"outward-rounded bounds enclose exact finite endpoints for "+r);
 Check(!Needs(c,e,r.min,r.max),"recovered bounds are idempotent for "+r);
}
// Deterministic fixture exercises small extents at large positions, mirrored
// coordinate ranges, arbitrary scale and one-axis-degenerate map geometry.
var random=new Random(71126);
for(int i=0;i<160;i++)
{
 float a=(float)((random.NextDouble()-.5)*2e7),b=(float)(a+Math.Pow(10,random.NextDouble()*6-4));
 float c=P.Midpoint(a,b),e=P.EnclosingExtent(a,b,c);
 Check((double)c-e<=a&&(double)c+e>=b,"fixture endpoints enclosed "+i);
 Check(!Needs(c,e,a,b),"fixture second pass does not recreate a mesh "+i);
}
string LocateSource()
{
 foreach(string start in new[]{AppContext.BaseDirectory,Environment.CurrentDirectory})
  for(var folder=new DirectoryInfo(start);folder!=null;folder=folder.Parent)
  {
   string candidate=Path.Combine(folder.FullName,"Editor","MapGeometryBoundsPolicy.cs");
   if(File.Exists(candidate))return candidate;
  }
 throw new FileNotFoundException("Run this source-linked fixture from its repository checkout.");
}
string src=LocateSource();
File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"results.json"),JsonSerializer.Serialize(new{Passed=checks.Count,Checks=checks,Source=src,SHA256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(src)))},new JsonSerializerOptions{WriteIndented=true}));
Console.WriteLine("PASS "+checks.Count+" actual-source bounds policy checks.");
