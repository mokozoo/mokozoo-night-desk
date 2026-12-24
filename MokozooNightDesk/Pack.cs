using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.IO;

class Pack{
 static int[] Pixels(Bitmap b){
  var d=b.LockBits(new Rectangle(0,0,b.Width,b.Height),ImageLockMode.ReadOnly,PixelFormat.Format32bppPArgb);
  var p=new int[b.Width*b.Height];
  Marshal.Copy(d.Scan0,p,0,p.Length); b.UnlockBits(d);return p;
 }
 static void Main(){
   using(var a=new Art())using(var w=new BinaryWriter(File.Create("moon.dat"))){
    a.DrawPanel(false,-1);
    var bg=Pixels(a.panel);
    for(int j=1120*234;j<bg.Length;j++)w.Write(bg[j]);
    const int n=48;
    for(int j=0;j<n;j++){
      a.Animate((int)Math.Round(j*128.0/n));
      using(var b=new Bitmap(672,140,PixelFormat.Format32bppPArgb))using(var g=Graphics.FromImage(b)){
        g.InterpolationMode=InterpolationMode.HighQualityBicubic;g.PixelOffsetMode=PixelOffsetMode.HighQuality;
        g.DrawImage(a.strip,new Rectangle(0,0,672,140),0,0,1120,234,GraphicsUnit.Pixel);g.Flush();
        var p=Pixels(b);
        using(var mem=new MemoryStream())using(var enc=new BinaryWriter(mem)){
         for(int i=0;i<p.Length;){
           if(p[i]==0){i++;continue;}
           int start=i;while(i<p.Length&&p[i]!=0)i++;
           enc.Write(start);enc.Write(i-start);
           for(int k=start;k<i;k++)enc.Write(p[k]);
         }
         w.Write((int)mem.Length);w.Write(mem.ToArray());
        }
      }
    }
   }
 }
}