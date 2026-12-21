using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Reflection;
using System.Windows.Forms;
class VisualCheck {
 [STAThread] static void Main(string[] a){
 Application.EnableVisualStyles();
 var f=new MainForm(false, AppSettingsStore.InMemory()); var flags=BindingFlags.Instance|BindingFlags.NonPublic;
 var c=(ScanCoordinator)typeof(MainForm).GetField("scanCoordinator",flags).GetValue(f);
 c.Pause(); f.Show(); Application.DoEvents();
 var apply=typeof(MainForm).GetMethod("ApplyScanCompletion",flags);
 int id=0;
 foreach(int ch in new[]{0,1,2}){
 var r=new BatteryResult{Ok=true,DeviceId="demo",Product="MCHOSE A7 V3 Ultra+",Protocol="MC",Battery=ch==2?100:90,ChargeStatus=ch,Full=ch==2,ConnectMode=1,Vid=0x3837,Pid=0x1018};
 var done=new ScanCompletion{Succeeded=true,FullScan=true,ScanId=++id,ScanStartedUtc=DateTime.UtcNow};done.Results.Add(r);apply.Invoke(f,new object[]{done});
 var t=DateTime.UtcNow.AddMilliseconds(260);while(DateTime.UtcNow<t){Application.DoEvents();System.Threading.Thread.Sleep(10);}
 using(var b=new Bitmap(f.Width,f.Height)){f.DrawToBitmap(b,new Rectangle(Point.Empty,b.Size));b.Save(System.IO.Path.Combine(a[0],"window-"+ch+".png"),ImageFormat.Png);}
 }
 var menu=(NotifyIcon)typeof(MainForm).GetField("tray",flags).GetValue(f);
 Console.WriteLine("Menu: "+menu.ContextMenuStrip.Items.Count);
 var before=ResourceCounts.Capture();
 for(int i=0;i<500;i++){f.Hide();f.Show();}
 Application.DoEvents();
 var after=ResourceCounts.Capture();Console.WriteLine("500 show/hide: GDI "+before.Gdi+" -> "+after.Gdi+", USER "+before.User+" -> "+after.User);
 typeof(MainForm).GetField("exitRequested",flags).SetValue(f,true);f.Close();f.Dispose();
 }
}
