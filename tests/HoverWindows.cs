// Compile alongside Hover.cs with /main:HoverWindows into the installed ledger directory.
using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

class HoverWindows {
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h,int key);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int height,int flags);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    static void Check(bool valid,string message) {
        if(!valid) throw new Exception(message);
    }
    static void TestSwitch() {
        string dir=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        string file=Path.Combine(dir,"config.toml");
        Environment.SetEnvironmentVariable("CODEX_HOME",dir);
        try {
            var settings=new ThemeCache();
            long now=0;
            foreach(var value in new[]{"true","false","true"}) {
                File.WriteAllText(file,"[plugins.\"token-ledger@lumin-local\"]\nenabled = "+value);
                now+=1500;
                File.SetLastWriteTimeUtc(file,DateTime.UtcNow.AddMilliseconds(now));
                var task=settings.Check(now);
                while(!task.IsCompleted) {Application.DoEvents();Thread.Sleep(10);}
                task.GetAwaiter().GetResult();
                Check(settings.Disabled==(value=="false"),"unexpected switch state");
            }
        } finally {
            File.Delete(file);
            Directory.Delete(dir);
        }
    }
    [STAThread] static int Main() {
        try {
            Application.EnableVisualStyles();
            TestSwitch();
            Console.WriteLine("Enabled -> paused -> enabled OK");
            using(var tip=new Tip()) {
                var fg=GetForegroundWindow();
                var item=new Usage {kind="session",name="sample",price="$0.00",values=new long[4]};
                var colors=new TipPalette(new DesktopTheme(),false,false);
                var h=tip.Handle;
                for(int i=0;i<3;i++) {
                    if(i!=0) {
                        Check(SetWindowPos(h,new IntPtr(-2),0,0,0,0,19),"demotion failed");
                        Check((GetWindowLong(h,-20)&8)==0,"failed to simulate lost z-order");
                    }
                    tip.Present(item,new Rectangle(5,45,300,40),new Point(100,60),1,colors);
                    Check(IsWindowVisible(h) && (GetWindowLong(h,-20)&8)!=0,"not topmost");
                    Check(GetForegroundWindow()==fg,"focus stolen");
                    if(i==0) tip.Hide();
                }
            }
            Console.WriteLine("First show, reshow and stationary hover OK");
            return 0;
        } catch(Exception ex) {
            Console.WriteLine(ex.Message);
            return 1;
        }
    }
}
