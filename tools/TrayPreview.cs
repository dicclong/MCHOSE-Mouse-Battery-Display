using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
class TrayPreview {
 static void Main(string[] args){
 int[] values={90,45,25,10,3,90,100};
 using(var b=new Bitmap(558,126))
 using(var g=Graphics.FromImage(b)){
 g.Clear(Color.FromArgb(32,32,32));
 using(var light=new SolidBrush(Color.FromArgb(242,243,245)))g.FillRectangle(light,0,63,558,63);
 using(var font=new Font("Segoe UI",9))
 for(int i=0;i<values.Length;i++){
 var icon=MainForm.MakeIconPublic(values[i],i==5,i==6);
 using(var bmp=icon.ToBitmap()){
 int x=12+i*78;
 g.InterpolationMode=InterpolationMode.HighQualityBicubic;
 for(int row=0;row<2;row++){
 int y=8+63*row;g.DrawImage(bmp,new Rectangle(x,y,32,32));g.DrawImage(bmp,new Rectangle(x+38,y+8,16,16));
 g.DrawString(i==5?"90% +":i==6?"100%":values[i]+"%",font,row==0?Brushes.White:Brushes.Black,x,y+33);
 }
 }}
 b.Save(args[0],ImageFormat.Png);
 }
 MainForm.ClearIconCache();
 }
}
