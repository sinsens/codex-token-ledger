using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Automation;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;
using Point = System.Drawing.Point;

public class Usage {
    public bool compact;
    static readonly string[] Units={"","K","M","B","T"};
    public string Tokens(long n) {
        var culture=System.Globalization.CultureInfo.InvariantCulture;
        if(!compact || n<1000) return n.ToString("N0",culture);
        int index=1;
        decimal divisor=1000;
        while(index<Units.Length-1 && n>=999.995m*divisor) { index++; divisor*=1000; }
        return Math.Round(n/divisor,2,MidpointRounding.AwayFromZero).ToString("0.##",culture)+" "+Units[index];
    }
    public string name, kind, price;
    public long total;
    public int count;
    public long[] values;
}

static class Ledger {
    public static readonly string Root = AppDomain.CurrentDomain.BaseDirectory;
    static string Key(string text) {
        return Regex.Replace(text ?? "", @"\s+", " ").Trim();
    }
    public static Usage Match(Usage[] items, string kind, string title) {
        string text = Key(title);
        if (text.Length == 0) return null;
        bool shortened = text.EndsWith("…") || text.EndsWith("...");
        string prefix = text.TrimEnd('…','.').Trim();
        var matches = items.Where(x => {
            if(x.kind!=kind) return false;
            string name=Key(x.name);
            return name==text || (shortened && prefix.Length>=12 && name.StartsWith(prefix,StringComparison.Ordinal))
                || (name.EndsWith("…") && name.Length>=20 && text.StartsWith(name.TrimEnd('…'),StringComparison.Ordinal));
        })
            .Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }
    public static Usage[] Load() {
        var info = new ProcessStartInfo(Path.Combine(Root, @"runtime\Scripts\python.exe"),
            "-B \"" + File.ReadAllText(Path.Combine(Root,"hover-path.txt")).Trim() + "\"");
        info.CreateNoWindow = true;
        info.UseShellExecute = false;
        info.RedirectStandardOutput = true;
        info.WorkingDirectory = Root;
        using (var proc = Process.Start(info)) {
            string output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit();
            if (proc.ExitCode != 0) throw new IOException();
            return new JavaScriptSerializer().Deserialize<Usage[]>(output);
        }
    }
}

class Tip : Form {
    Usage item;
    float scale;
    public Tip() {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        BackColor = Color.FromArgb(24,27,51);
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        TopMost = true;
        Opacity = 0.98;
        Text = "Codex 用量提示";
    }
    protected override bool ShowWithoutActivation { get { return true; } }
    protected override CreateParams CreateParams {
        get {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000 | 0x80 | 0x20 | 0x80000; // no activation, tool window, click-through
            return cp;
        }
    }
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int key, ref int val, int size);
    protected override void OnHandleCreated(EventArgs e) {
        base.OnHandleCreated(e);
        int round = 2;
        DwmSetWindowAttribute(Handle,33,ref round,4);
    }
    int S(int n) { return (int)Math.Round(n * scale); }
    public void Present(Usage value, Rectangle row, Point mouse, float dpi) {
        if (item == value && Visible && scale == dpi) return;
        item = value;
        scale = dpi;
        Rectangle area = Screen.FromPoint(mouse).WorkingArea;
        int width = S(316), height = S(266);
        int x = row.Right + S(10);
        if (x + width > area.Right) x = mouse.X - width - S(16);
        x = Math.Max(area.Left,Math.Min(x,area.Right-width));
        int y = Math.Max(area.Top,Math.Min(row.Top,area.Bottom-height));
        if (new Rectangle(x,y,width,height).Contains(mouse))
            y = mouse.Y + height + S(15) < area.Bottom ? mouse.Y + S(15) : mouse.Y - height - S(15);
        Bounds = new Rectangle(x,y,width,height);
        Invalidate();
        if (!Visible) Show();
    }
    void Label(Graphics g, string text, int y, int size, Color color, bool right, bool bold, int inset=0) {
        using (var font = new Font("Microsoft YaHei UI",size*scale,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel))
            TextRenderer.DrawText(g,text,font,new Rectangle(S(16+inset),S(y),S(284-inset),S(size+10)),color,
                TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis |
                TextFormatFlags.VerticalCenter | (right?TextFormatFlags.Right:TextFormatFlags.Left));
    }
    protected override void OnPaint(PaintEventArgs e) {
        if (item == null) return;
        Graphics g=e.Graphics;
        Color sub=Color.FromArgb(196,202,229), mint=Color.FromArgb(97,229,201);
        Color[] palette={Color.FromArgb(153,148,255),mint,Color.FromArgb(255,196,102),Color.FromArgb(255,136,170)};
        using(var top=new System.Drawing.Drawing2D.LinearGradientBrush(
                new Rectangle(0,0,Width,S(108)),Color.FromArgb(49,47,94),BackColor,90f))
            g.FillRectangle(top,0,0,Width,S(108));
        Label(g,item.kind=="project" ? "项目  ·  "+item.count+" 个会话" : "会话",10,12,palette[0],false,true);
        Label(g,item.name,33,14,Color.White,false,true);
        string amount=item.Tokens(item.total);
        Label(g,amount,58,amount.Length>15?17:24,Color.White,false,true);
        Label(g,"Token",65,13,sub,true,false);
        int start=S(18), width=S(280), end=start;
        long used=0;
        using(var track=new SolidBrush(Color.FromArgb(54,60,89)))
            g.FillRectangle(track,start,S(99),width,S(5));
        string[] labels={"普通输入","缓存读取","缓存写入","输出"};
        for(int i=0;i<4;i++) {
            used+=item.values[i];
            int next=start+(int)Math.Round((double)used/Math.Max(1,item.total)*width);
            using(var brush=new SolidBrush(palette[i])) {
                if(next>end) g.FillRectangle(brush,end,S(99),next-end,S(5));
                g.FillEllipse(brush,start,S(122+24*i),S(8),S(8));
            }
            end=next;
            Label(g,labels[i],114+24*i,13,sub,false,false,15);
            Label(g,item.Tokens(item.values[i]),114+24*i,13,Color.White,true,false);
        }
        using (var pen = new Pen(Color.FromArgb(61,66,100))) g.DrawLine(pen,S(18),S(218),S(298),S(218));
        Label(g,"预估费用 · USD",230,13,sub,false,false);
        Label(g,item.price,227,17,mint,true,true);
    }
}

class Hover : ApplicationContext {
    delegate void WinEvent(IntPtr hook,uint evt,IntPtr hwnd,int obj,int child,uint thread,uint time);
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint from,uint to,IntPtr module,WinEvent cb,uint pid,uint tid,uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out int pid);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd,uint flag);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr mode);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd,out Edges rect);
    struct Edges {public int left,top,right,bottom;}
    static bool Codex(IntPtr hwnd) {
        int pid;
        if(hwnd==IntPtr.Zero || GetWindowThreadProcessId(hwnd,out pid)==0) return false;
        try {
            using(var proc=Process.GetProcessById(pid)) {
                if (!proc.ProcessName.Equals("ChatGPT",StringComparison.OrdinalIgnoreCase) &&
                    !proc.ProcessName.Equals("Codex",StringComparison.OrdinalIgnoreCase)) return false;
                string path=proc.MainModule.FileName;
                return path.IndexOf(@"\OpenAI.Codex_",StringComparison.OrdinalIgnoreCase)>=0 &&
                       Path.GetDirectoryName(path).EndsWith(@"\app",StringComparison.OrdinalIgnoreCase);
            }
        } catch(Exception) {return false;}
    }

    class Row {
        public string kind,title;
        public Rectangle bounds;
    }
    static Row Identify(AutomationElement node) {
        var c=node.Current;
        string cls=c.ClassName ?? "";
        if(c.ControlType!=ControlType.Button || !cls.Contains("sidebar-item")) return null;
        string kind=cls.Contains("folder-row")?"project":cls.Contains("sidebar-thread")?"session":null;
        if(kind==null || c.IsOffscreen) return null;
        var b=c.BoundingRectangle;
        if(b.IsEmpty) return null;
        return new Row {kind=kind,title=c.Name,bounds=new Rectangle((int)b.X,(int)b.Y,(int)b.Width,(int)b.Height)};
    }
    static Row At(Point p,IntPtr window) {
        if(GetAncestor(WindowFromPoint(p),2)!=window) return null;
        try {
            var node=AutomationElement.FromPoint(new System.Windows.Point(p.X,p.Y));
            for(int i=0;node!=null && i<6;i++) {
                var row=Identify(node);
                if(row!=null && row.bounds.Contains(p)) return row;
                if(node.Current.ControlType==ControlType.Document) break;
                node=TreeWalker.ControlViewWalker.GetParent(node);
            }
        } catch(Exception) { /* The row may disappear during scrolling. */ }
        return null;
    }

    readonly Timer timer=new Timer {Interval=80};
    readonly Tip tip=new Tip();
    readonly Stopwatch clock=Stopwatch.StartNew();
    readonly WinEvent callback;
    IntPtr hook,window;
    Point anchor;
    Row row;
    long since,checkAt,refreshAt;
    bool loading;
    DateTime unitsChanged;
    Usage[] cache;
    float dpi;
    public Hover() {
        callback=(h,e,w,o,c,t,m)=>Activate(w);
        hook=SetWinEventHook(3,3,IntPtr.Zero,callback,0,0,0); // foreground transitions only
        timer.Tick+=(s,e)=>Tick();
        var handle=tip.Handle;
        Activate(GetForegroundWindow());
    }
    void Activate(IntPtr hwnd) {
        if(hwnd==window && hwnd!=IntPtr.Zero) return;
        Reset();
        window=Codex(hwnd)?hwnd:IntPtr.Zero;
        if(window!=IntPtr.Zero) dpi=Math.Max(1,GetDpiForWindow(window)/96f);
        timer.Interval=window==IntPtr.Zero?1000:60;
        timer.Enabled=window!=IntPtr.Zero || hook==IntPtr.Zero;
    }
    void Reset() {
        if(tip.Visible) tip.Hide();
        row=null;
        since=clock.ElapsedMilliseconds;
        checkAt=since+180;
        anchor=Cursor.Position;
    }
    async void Refresh() {
        loading=true;
        try {
            cache=await Task.Run(()=>Ledger.Load());
            refreshAt=clock.ElapsedMilliseconds+20000;
        } catch(Exception) {
            cache=null;
            refreshAt=clock.ElapsedMilliseconds+5000;
        } finally {
            loading=false;
            if(row!=null) checkAt=0;
        }
    }
    void Tick() {
        IntPtr fg=GetForegroundWindow();
        if(fg!=window || window==IntPtr.Zero) { Activate(fg); return; }
        Point p=Cursor.Position;
        long now=clock.ElapsedMilliseconds;
        if(Control.MouseButtons!=MouseButtons.None || (row!=null && !row.bounds.Contains(p))) {
            Reset(); return;
        }
        if(row==null && (Math.Abs(p.X-anchor.X)>3 || Math.Abs(p.Y-anchor.Y)>3)) {
            Reset(); return;
        }
        if(now<checkAt) return;
        Edges b;
        dpi=Math.Max(1,GetDpiForWindow(window)/96f);
        if(!GetWindowRect(window,out b) || p.X<b.left || p.X>Math.Min(b.right,b.left+620*dpi) ||
            p.Y<b.top || p.Y>b.bottom) { if(row!=null) Reset(); checkAt=now+1200; return; }
        var hit=At(p,window);
        if(hit==null) {
            if(row!=null) Reset();
            checkAt=now+1000; return;
        }
        if(row!=null && (hit.title!=row.title || hit.kind!=row.kind || hit.bounds!=row.bounds)) {
            Reset(); return;
        }
        row=hit;
        var stamp=File.GetLastWriteTimeUtc(Path.Combine(Ledger.Root,@"data\units.changed"));
        if(stamp!=unitsChanged && !loading) {
            unitsChanged=stamp;
            cache=null;
            refreshAt=0;
        }
        checkAt=now<since+400?since+400:now+480;
        if(!loading && now>=refreshAt) Refresh();
        if(now<since+400) return;
        if(loading && cache==null) {checkAt=now+500;return;}
        Usage found=cache==null?null:Ledger.Match(cache,row.kind,row.title);
        if(found==null) {tip.Hide();return;}
        if(GetForegroundWindow()==window && row.bounds.Contains(Cursor.Position))
            tip.Present(found,row.bounds,p,dpi);
    }
    protected override void Dispose(bool disposing) {
        if(hook!=IntPtr.Zero) UnhookWinEvent(hook);
        timer.Dispose();
        tip.Dispose();
        base.Dispose(disposing);
    }

    static void Probe(string file) {
        var cache=Ledger.Load();
        int projects=0,sessions=0,hit=0,matched=0;
        var window=GetForegroundWindow();
        bool foreground=Codex(window);
        if(!foreground) {
            foreach(var p in Process.GetProcessesByName("ChatGPT"))
                if(Codex(p.MainWindowHandle)) {window=p.MainWindowHandle;break;}
        }
        var root=AutomationElement.FromHandle(window);
        var nodes=root.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button));
        var results=new List<string>();
        foreach(AutomationElement node in nodes) {
            Row r;
            try { r=Identify(node); }
            catch(ElementNotAvailableException) { continue; }
            catch(COMException) { continue; }
            if(r==null) continue;
            var pt=new Point(r.bounds.X+r.bounds.Width/2,r.bounds.Y+r.bounds.Height/2);
            Row actual=At(pt,window);
            if(actual==null || r.title!=actual.title) continue;
            hit++;
            var match=Ledger.Match(cache,r.kind,r.title);
            if(match==null) continue;
            matched++;
            if(r.kind=="project") projects++; else sessions++;
            results.Add(r.kind+" "+pt.X+" "+pt.Y+" "+match.total);
        }
        results.Insert(0,"foreground="+foreground+" hit="+hit+" matched="+matched+" projects="+projects+" sessions="+sessions);
        File.WriteAllLines(file,results);
    }
    [STAThread] static void Main(string[] args) {
        SetProcessDpiAwarenessContext(new IntPtr(-4));
        Application.EnableVisualStyles();
        if(args.Length==2 && args[0]=="--probe") {
            try {Probe(args[1]);} catch(Exception) {Environment.Exit(2);}
            return;
        }
        if(args.Length==1 && args[0]=="--test") {
            var units=new Usage {compact=true};
            if(units.Tokens(999)!="999" || units.Tokens(1000)!="1 K" ||
               units.Tokens(999995)!="1 M" || units.Tokens(376215000)!="376.22 M" ||
               units.Tokens(16739471228)!="16.74 B" || units.Tokens(1000000000000)!="1 T")
                Environment.Exit(1);
            units.compact=false;
            if(units.Tokens(1000000)!="1,000,000") Environment.Exit(1);
            var one=new Usage {kind="session",name="a long unique name"};
            var two=new Usage {kind="session",name="a long unique name 2"};
            if(Ledger.Match(new[]{one,two},"session","a long unique…")!=null ||
               Ledger.Match(new[]{one,one},"session",one.name)!=null ||
               Ledger.Match(new[]{one},"project",one.name)!=null ||
               Ledger.Match(new[]{one},"session","a long unique…")!=one) Environment.Exit(1);
            return;
        }
        bool created;
        using(var mutex=new Mutex(true,@"Local\CodexTokenLedgerHover",out created)) {
            if(!created) return;
            using(var context=new Hover()) Application.Run(context);
        }
    }
}
