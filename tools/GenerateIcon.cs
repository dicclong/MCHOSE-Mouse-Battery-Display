using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Collections.Generic;
class IconArt {
 static GraphicsPath Round(RectangleF b,float r) {
 var p=new GraphicsPath();float d=r*2;
 p.AddArc(b.X,b.Y,d,d,180,90);p.AddArc(b.Right-d,b.Y,d,d,270,90);
 p.AddArc(b.Right-d,b.Bottom-d,d,d,0,90);p.AddArc(b.X,b.Bottom-d,d,d,90,90);p.CloseFigure();return p;
 }
 static Bitmap Paint(int size){
 var b=new Bitmap(size,size,PixelFormat.Format32bppArgb);
 using(var g=Graphics.FromImage(b)){
 g.ScaleTransform(size/256f,size/256f);g.Clear(Color.Transparent);g.SmoothingMode=SmoothingMode.AntiAlias;
 using(var p=Round(new RectangleF(4,4,248,248),49))
 using(var brush=new LinearGradientBrush(new PointF(0,0),new PointF(256,256),Color.FromArgb(37,50,70),Color.FromArgb(16,24,39)))g.FillPath(brush,p);
 using(var shadow=Round(new RectangleF(47,38,162,190),76))
 using(var brush=new SolidBrush(Color.FromArgb(75,0,0,0)))g.FillPath(brush,shadow);
 using(var p=Round(new RectangleF(43,28,170,194),80)){
 using(var brush=new LinearGradientBrush(new PointF(43,28),new PointF(213,222),Color.FromArgb(248,250,252),Color.FromArgb(171,185,202)))g.FillPath(brush,p);
 g.SetClip(p);
 using(var brush=new LinearGradientBrush(new PointF(43,126),new PointF(213,222),Color.FromArgb(134,239,172),Color.FromArgb(21,128,61)))g.FillRectangle(brush,43,132,170,90);
 using(var pen=new Pen(Color.FromArgb(74,95,115),size<=32?9f:5f)){g.DrawLine(pen,128,28,128,92);g.DrawLine(pen,43,116,213,116);}
 g.ResetClip();
 using(var pen=new Pen(Color.FromArgb(216,229,239),size<=32?6:3))g.DrawPath(pen,p);
 }
 using(var p=Round(new RectangleF(114,46,28,59),14))using(var brush=new SolidBrush(Color.FromArgb(39,53,70)))g.FillPath(brush,p);
 using(var pen=new Pen(Color.FromArgb(151,164,182),size<=32?5:3))g.DrawLine(pen,128,58,128,80);
 if(size>=40){using(var p=Round(new RectangleF(77,159,102,32),8))using(var pen=new Pen(Color.FromArgb(220,255,232),4))g.DrawPath(pen,p);
 using(var brush=new SolidBrush(Color.FromArgb(235,255,239)))g.FillRectangle(brush,85,167,70,16);
 using(var brush=new SolidBrush(Color.FromArgb(220,255,232)))g.FillRectangle(brush,180,169,6,12);}
 }return b;
 }
 static void Main(string[] args){
 int[] sizes={16,20,24,32,40,48,64,96,128,256};var data=new List<byte[]>();
 foreach(int s in sizes)using(var b=Paint(s))using(var m=new MemoryStream()){b.Save(m,ImageFormat.Png);data.Add(m.ToArray());if(s==256)b.Save(args[1],ImageFormat.Png);}
 using(var f=new BinaryWriter(File.Create(args[0]))){f.Write((ushort)0);f.Write((ushort)1);f.Write((ushort)sizes.Length);int offset=6+16*sizes.Length;
 for(int i=0;i<sizes.Length;i++){byte s=(byte)(sizes[i]%256);f.Write(s);f.Write(s);f.Write((byte)0);f.Write((byte)0);f.Write((ushort)1);f.Write((ushort)32);f.Write(data[i].Length);f.Write(offset);offset+=data[i].Length;}
 foreach(var a in data)f.Write(a);}
 }
}
