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
    public bool compact, partial;
    static readonly string[] Units={"","K","M","B","T"};
    public string Tokens(long n) {
        var culture=System.Globalization.CultureInfo.InvariantCulture;
        if(!compact || n<1000) return n.ToString("N0",culture);
        int index=1;
        decimal divisor=1000;
        while(index<Units.Length-1 && n>=999.995m*divisor) { index++; divisor*=1000; }
        return Math.Round(n/divisor,2,MidpointRounding.AwayFromZero).ToString("0.##",culture)+" "+Units[index];
    }
    public string name, kind, price, project, path;
    public string[] aliases;
    public bool desktop;
    public long total, activity;
    public int count, active;
    public long[] values;
}

static class Ledger {
    public static readonly string Root = AppDomain.CurrentDomain.BaseDirectory;
    static string Key(string text) {
        return Regex.Replace((text ?? "").Replace("\u200b","").Replace("\u200e","").Replace("\u200f",""),
            @"\s+", " ").Trim();
    }
    public static Usage Match(Usage[] items, string kind, string title, string context=null) {
        string text = Key(title);
        if (text.Length == 0) return null;
        bool shortened = text.EndsWith("…") || text.EndsWith("...");
        string prefix = text.TrimEnd('…','.').Trim();
        var matches = items.Where(x => {
            if(x.kind!=kind) return false;
            string name=Key(x.name);
            return name==text || (shortened && prefix.Length>=12 && name.StartsWith(prefix,StringComparison.Ordinal))
                || (name.EndsWith("…") && name.Length>=20 && text.StartsWith(name.TrimEnd('…'),StringComparison.Ordinal));
        }).ToArray();
        if(matches.Length==0 && kind=="session") {
            string hash;
            using(var sha=System.Security.Cryptography.SHA256.Create())
                hash=BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(text))).Replace("-","").ToLowerInvariant();
            matches=items.Where(x=>x.kind==kind && x.aliases!=null && x.aliases.Contains(hash)).ToArray();
        }
        if(kind=="project" && matches.Any(x=>x.desktop)) matches=matches.Where(x=>x.desktop).ToArray();
        if(!String.IsNullOrEmpty(context) && matches.Length>1)
            matches=matches.Where(x=>Key(kind=="session"?x.project:x.path)==Key(context)).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }
    static T Query<T>(bool theme) {
        var info = new ProcessStartInfo(Path.Combine(Root, @"runtime\Scripts\python.exe"),
            (theme ? "-B -S \"" : "-B \"") + File.ReadAllText(Path.Combine(Root,"hover-path.txt")).Trim()
            + (theme ? "\" --theme" : "\""));
        info.CreateNoWindow = true;
        info.UseShellExecute = false;
        info.RedirectStandardOutput = true;
        info.WorkingDirectory = Root;
        using (var proc = Process.Start(info)) {
            string output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit();
            if (proc.ExitCode != 0) throw new IOException();
            return new JavaScriptSerializer().Deserialize<T>(output);
        }
    }
    public static Usage[] Load() { return Query<Usage[]>(false); }
    public static DesktopTheme LoadTheme() { return Query<DesktopTheme>(true); }
}

class ThemeColors {
    public string surface { get; set; }
    public string ink { get; set; }
    public string accent { get; set; }
}

class DesktopTheme {
    public bool disabled { get; set; }
    public string mode { get; set; }
    public ThemeColors light { get; set; }
    public ThemeColors dark { get; set; }
    public bool IsDark(bool systemDark) {
        return mode=="dark" || (mode!="light" && systemDark);
    }
    public static bool SystemDark() {
        try {
            return (int)Microsoft.Win32.Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1)==0;
        } catch(Exception) { return false; }
    }
}

sealed class TipPalette {
    public readonly Color background, text, secondary, border, rule;
    public readonly Color[] series;
    static Color Parse(string value, int fallback) {
        int rgb;
        if (value==null || value.Length!=7 || value[0]!='#' || !int.TryParse(value.Substring(1),
            System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out rgb))
            rgb=fallback;
        return Color.FromArgb(255, Color.FromArgb(rgb));
    }
    static Color Mix(Color a, Color b, int percent) {
        return Color.FromArgb(a.R+(b.R-a.R)*percent/100, a.G+(b.G-a.G)*percent/100,
                              a.B+(b.B-a.B)*percent/100);
    }
    static double Linear(byte channel) {
        double v=channel/255.0;
        return v<=0.04045 ? v/12.92 : Math.Pow((v+0.055)/1.055,2.4);
    }
    static double Luminance(Color c) {
        return .2126*Linear(c.R)+.7152*Linear(c.G)+.0722*Linear(c.B);
    }
    internal static double Contrast(Color a, Color b) {
        double x=Luminance(a)+.05, y=Luminance(b)+.05;
        return Math.Max(x,y)/Math.Min(x,y);
    }
    // Only adjust customized colors if they are too close to the surface.
    Color Readable(Color c, double minimum) {
        Color target=Luminance(background)>.179 ? Color.Black : Color.White;
        for(int p=0;p<100;p+=5) {
            var candidate=Mix(c,target,p);
            if(Contrast(candidate,background)>=minimum) return candidate;
        }
        return target;
    }
    public TipPalette(DesktopTheme theme, bool systemDark, bool highContrast) {
        if(highContrast) {
            background=SystemColors.Window;
            text=secondary=border=rule=SystemColors.WindowText;
            series=new[]{text,SystemColors.Highlight,text,SystemColors.Highlight};
            return;
        }
        bool dark=theme.IsDark(systemDark);
        var colors=(dark ? theme.dark : theme.light) ?? new ThemeColors();
        Color surface=Parse(colors.surface,dark?0x181818:0xffffff);
        Color ink=Parse(colors.ink,dark?0xf4f4f4:0x1a1c1f);
        background=dark ? Mix(surface,ink,5) : surface;
        text=Readable(ink,4.5);
        secondary=Readable(Mix(background,text,68),4.5);
        border=Mix(background,text,19);
        rule=Mix(background,text,13);
        Color accent=Parse(colors.accent,0x339cff);
        series=new[]{Readable(Mix(accent,text,13),3), Readable(Parse(null,dark?0x6cb9a4:0x31866f),3),
                     Readable(Parse(null,dark?0xd2aa6e:0xac762b),3), Readable(Mix(background,text,58),3)};
    }
}

class Tip : Form {
    Usage item;
    TipPalette palette;
    float scale;
    public Tip() {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        TopMost = true;
        Opacity = 0.997; // Initialize the click-through layered window, nearly opaque.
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
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int width,int height,uint flags);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd,int index);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    void RaiseTip(bool force) {
        // WinForms caches TopMost, even when Windows has removed WS_EX_TOPMOST.
        if(force || !IsWindowVisible(Handle) || (GetWindowLong(Handle,-20)&8)==0)
            SetWindowPos(Handle,new IntPtr(-1),0,0,0,0,0x1|0x2|0x10|0x40|0x200);
    }
    protected override void OnHandleCreated(EventArgs e) {
        base.OnHandleCreated(e);
        int round = 2;
        DwmSetWindowAttribute(Handle,33,ref round,4);
    }
    int S(int n) { return (int)Math.Round(n * scale); }
    const int CardWidth=492, CardHeight=218;
    string caption,relative,chats;
    public static Rectangle Place(Rectangle area, Rectangle row, Rectangle native, Point mouse, float dpi) {
        int gap=(int)Math.Ceiling(4*dpi);
        int width=Math.Min(area.Width,Math.Max((int)Math.Round(CardWidth*dpi),native.Width+gap*2));
        int height=Math.Min(area.Height,Math.Max((int)Math.Round(CardHeight*dpi),native.Height+gap*2));
        int x=row.Right;
        int y=row.Top+(row.Height-height)/2;
        if(!native.IsEmpty) {
            x=native.Left>=mouse.X ? native.Left-gap : native.Right+gap-width;
            y=native.Top+(native.Height-height)/2;
        } else if(x+width>area.Right && mouse.X-width-gap>=area.Left) {
            x=mouse.X-width-gap;
        }
        x=Math.Max(area.Left,Math.Min(x,area.Right-width));
        y=Math.Max(area.Top,Math.Min(y,area.Bottom-height));
        if(new Rectangle(x,y,width,height).Contains(mouse)) {
            if(mouse.X+width+1<=area.Right) x=mouse.X+1;
            else if(mouse.X-width>=area.Left) x=mouse.X-width;
            else y=mouse.Y+height+gap<area.Bottom ? mouse.Y+gap : Math.Max(area.Top,mouse.Y-height-gap);
        }
        return new Rectangle(x,y,width,height);
    }
    static string Ago(long ms) {
        if(ms<=0) return "";
        var elapsed=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()-ms;
        if(elapsed<60000) return "刚刚";
        long minutes=elapsed/60000;
        if(minutes<60) return minutes+" 分钟前";
        if(minutes<1440) return minutes/60+" 小时前";
        long days=minutes/1440;
        if(days<30) return days+" 天前";
        if(days<365) return days/30+" 个月前";
        return days/365+" 年前";
    }
    public void Present(Usage value, Rectangle row, Point mouse, float dpi, TipPalette colors, bool show=true,
                        Rectangle native=default(Rectangle),string title=null,string age=null,string chatCount=null) {
        var target=Place(Screen.FromPoint(mouse).WorkingArea,row,native,mouse,dpi);
        string time=age??Ago(value.activity);
        if (item==value && Visible && scale==dpi && palette==colors && Bounds==target &&
            relative==time && caption==title && chats==chatCount) {
            if(show) RaiseTip(false);
            return;
        }
        palette=colors;
        BackColor=colors.background;
        item=value;
        scale=dpi;
        caption=title;
        relative=time;
        chats=chatCount;
        Bounds=target;
        Invalidate();
        if(show) {
            if(!Visible) Show();
            RaiseTip(true);
        }
    }
    void Label(Graphics g,string text,int x,int y,int width,int size,Color color,bool right=false,bool bold=false,bool path=false) {
        using(var font=new Font("Microsoft YaHei UI",size*scale,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel))
            TextRenderer.DrawText(g,text,font,new Rectangle(S(x),S(y),S(width),S(size+10)),color,
                TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
                (path?TextFormatFlags.PathEllipsis:TextFormatFlags.EndEllipsis) |
                TextFormatFlags.VerticalCenter | (right?TextFormatFlags.Right:TextFormatFlags.Left));
    }
    protected override void OnPaint(PaintEventArgs e) {
        if(item==null) return;
        Graphics g=e.Graphics;
        Color sub=palette.secondary,ink=palette.text;
        using(var pen=new Pen(palette.border)) g.DrawRectangle(pen,0,0,ClientSize.Width-1,ClientSize.Height-1);
        int w=(int)Math.Round(ClientSize.Width/scale);
        bool project=item.kind=="project";
        string detail=project ? item.path : item.project;
        Label(g,caption??item.name,16,10,w-134,16,ink,false,true);
        Label(g,relative,w-116,11,100,13,sub,true);
        string scope=project ? "项目" : "会话";
        Label(g,String.IsNullOrEmpty(detail) ? scope : scope+"   /   "+detail,16,38,w-32,13,sub,false,false,project);
        string stamp="";
        if(item.activity>0 && item.activity<253402300800000L)
            stamp="最近活动  "+DateTimeOffset.FromUnixTimeMilliseconds(item.activity).ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        string count=project ? (chats??(item.active+" 次聊天")) : "";
        if(item.partial) count+=(count==""?"":"   ·   ")+"日志不完整";
        Label(g,stamp,16,61,w-228,12,sub);
        Label(g,count,w-226,61,210,12,sub,true);
        using(var pen=new Pen(palette.rule)) g.DrawLine(pen,S(18),S(90),S(w-18),S(90));
        Label(g,"累计 Token",16,97,180,12,sub);
        Label(g,"预估费用 · USD",w-204,97,188,12,sub,true);
        string amount=item.Tokens(item.total);
        Label(g,amount,14,116,w-214,amount.Length>20?15:amount.Length>14?19:23,ink,false,true);
        Label(g,item.price,w-200,120,185,item.price.Length>15?13:17,ink,true,true);
        int start=S(18),width=S(w-36),end=start;
        long used=0;
        using(var track=new SolidBrush(palette.rule)) g.FillRectangle(track,start,S(155),width,S(4));
        string[] labels={"普通输入","缓存读取","缓存写入","输出"};
        for(int i=0;i<4;i++) {
            used+=item.values[i];
            int next=start+(int)Math.Round((double)used/Math.Max(1,item.total)*width);
            int left=18+(i%2)*(w-12)/2,top=166+(i/2)*22;
            using(var brush=new SolidBrush(palette.series[i])) {
                if(next>end) g.FillRectangle(brush,end,S(155),next-end,S(4));
                g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.FillEllipse(brush,S(left),S(top+8),S(7),S(7));
                g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.Default;
            }
            end=next;
            Label(g,labels[i],left+12,top,64,12,sub);
            string number=item.Tokens(item.values[i]);
            Label(g,number,left+76,top,(w-12)/2-98,number.Length>19?9:number.Length>16?11:13,ink,true);
        }
    }
}

// Check the file timestamp at most once per second while Codex is active.
class ThemeCache {
    static readonly string Config=Path.Combine(Environment.GetEnvironmentVariable("CODEX_HOME") ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex"),"config.toml");
    DesktopTheme theme=new DesktopTheme();
    DateTime? stamp;
    public long NextCheck { get; private set; }
    public bool Disabled { get { return theme.disabled; } }
    bool busy,systemDark,highContrast;
    public TipPalette Palette { get; private set; }

    public async Task Check(long now) {
        if (busy || now<NextCheck) return;
        busy=true;
        NextCheck=now+1000;
        try {
            DateTime modified=File.GetLastWriteTimeUtc(Config);
            bool changed=stamp!=modified;
            if(changed) {
                theme=File.Exists(Config) ? await Task.Run(()=>Ledger.LoadTheme()) : new DesktopTheme();
                stamp=modified;
            }
            bool dark=theme.mode!="dark" && theme.mode!="light" && DesktopTheme.SystemDark();
            bool contrast=SystemInformation.HighContrast;
            if(Palette==null || changed || dark!=systemDark || contrast!=highContrast) {
                systemDark=dark;
                highContrast=contrast;
                Palette=new TipPalette(theme,dark,contrast);
            }
        } catch(Exception) {
            NextCheck=now+2000;
            if(Palette==null) Palette=new TipPalette(new DesktopTheme(),DesktopTheme.SystemDark(),SystemInformation.HighContrast);
        } finally { busy=false; }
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
        public string kind,title,age,chats;
        public string[] hints;
        public Rectangle bounds,native;
        public AutomationElement source;
    }
    static Rectangle Box(System.Windows.Rect b) {
        if(b.IsEmpty || b.Width<=0 || b.Height<=0) return Rectangle.Empty;
        return Rectangle.FromLTRB((int)b.Left,(int)b.Top,(int)Math.Ceiling(b.Right),(int)Math.Ceiling(b.Bottom));
    }
    static string Kind(string cls) {
        if(String.IsNullOrEmpty(cls)) return null;
        if(cls.Contains("folder-row") && cls.Contains("sidebar")) return "project";
        if(cls.Contains("sidebar-thread")) return "session";
        return null;
    }
    static Row Identify(AutomationElement node) {
        var c=node.Current;
        string kind=Kind(c.ClassName);
        if(kind==null || c.IsOffscreen) return null;
        var b=Box(c.BoundingRectangle);
        if(b.IsEmpty) return null;
        return new Row {kind=kind,title=c.Name,bounds=b,source=node};
    }
    static AutomationElement shell,panel;
    static IntPtr owner;
    static readonly Condition Buttons=new OrCondition(
        new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button),
        new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Hyperlink),
        new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.TreeItem),
        new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.ListItem));
    static readonly Condition Groups=new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Group);
    // Walk only the outer document containers. The conversation area is never searched for row names.
    static bool FindPanel(AutomationElement parent,Point p,int depth) {
        if(depth==0) return false;
        var groups=parent.FindAll(TreeScope.Children,Groups);
        foreach(AutomationElement child in groups) {
            if((child.Current.ClassName??"").Contains("app-shell-left-panel")) {
                panel=child;
                shell=parent;
                return true;
            }
        }
        foreach(AutomationElement child in groups) {
            if(Box(child.Current.BoundingRectangle).Contains(p) && FindPanel(child,p,depth-1)) return true;
        }
        return false;
    }
    static bool Locate(IntPtr window,Point p) {
        if(window==owner && panel!=null) {
            var bounds=Box(panel.Current.BoundingRectangle);
            if(!bounds.IsEmpty) return bounds.Contains(p);
        }
        owner=window;
        panel=shell=null;
        var doc=AutomationElement.FromHandle(window).FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Document));
        return doc!=null && FindPanel(doc,p,4) && Box(panel.Current.BoundingRectangle).Contains(p);
    }
    static Row BehindOverlay(Point p) {
        // Chromium sometimes returns the transparent viewport, not the button under it.
        // Batch geometry into one UIA request; fetch the title only for the row at the pointer.
        var request=new CacheRequest();
        request.Add(AutomationElement.BoundingRectangleProperty);
        request.Add(AutomationElement.ClassNameProperty);
        AutomationElementCollection nodes;
        using(request.Activate()) nodes=panel.FindAll(TreeScope.Descendants,Buttons);
        foreach(AutomationElement node in nodes) {
            if(Kind(node.Cached.ClassName)==null || !Box(node.Cached.BoundingRectangle).Contains(p)) continue;
            Row r=Identify(node);
            if(r!=null && r.bounds.Contains(p)) return r;
        }
        return null;
    }
    static readonly Regex Relative=new Regex(@"^(刚刚|昨天|今天|前天|\d+\s*(秒|分钟|小时|天|周|个月|月|年)前|\d+\s*(seconds?|minutes?|hours?|days?|weeks?|months?|years?) ago)$",RegexOptions.IgnoreCase);
    static void ReadPopup(Row r) {
        if(shell==null) return;
        int mid=r.bounds.Top+r.bounds.Height/2;
        foreach(AutomationElement layer in shell.FindAll(TreeScope.Children,Groups)) {
            string css=layer.Current.ClassName??"";
            if(!css.Contains("zoom-adjusted-viewport") && !css.Contains("fixed inset-0")) continue;
            var popups=layer.FindAll(TreeScope.Descendants,new OrCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Window),
                new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.ToolTip)));
            foreach(AutomationElement popup in popups) {
                var c=popup.Current;
                if(!(c.ClassName??"").Contains("Popover-") && c.ControlType!=ControlType.ToolTip) continue;
                var b=Box(c.BoundingRectangle);
                if(b.IsEmpty || b.Top>mid || b.Bottom<mid || Math.Min(Math.Abs(b.Left-r.bounds.Right),
                    Math.Abs(b.Right-r.bounds.Left))>r.bounds.Height || b.Height>r.bounds.Height*9) continue;
                r.native=b;
                var hints=new List<string>();
                foreach(AutomationElement text in popup.FindAll(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Text))) {
                    var value=(text.Current.Name??"").Trim();
                    if(value==r.title || value.Length==0) continue;
                    if(Relative.IsMatch(value)) r.age=value;
                    else if(Regex.IsMatch(value,@"^\d+\s*次聊天$")) r.chats=value;
                    else hints.Add(value);
                }
                r.hints=hints.ToArray();
                return;
            }
        }
    }
    static Row At(Point p,IntPtr window,Row previous=null,bool inspect=true) {
        if(GetAncestor(WindowFromPoint(p),2)!=window) return null;
        try {
            Row hit=null;
            bool fallback=false;
            var node=AutomationElement.FromPoint(new System.Windows.Point(p.X,p.Y));
            for(int i=0;node!=null && i<10;i++) {
                var type=node.Current.ControlType;
                if(type==ControlType.Document) break;
                if(type==ControlType.Menu || type==ControlType.MenuItem || type==ControlType.Edit ||
                   type==ControlType.Window) return null;
                if(i==0 && (type==ControlType.Group || type==ControlType.ListItem || type==ControlType.Text))
                    fallback=true;
                var candidate=Identify(node);
                if(candidate!=null && candidate.bounds.Contains(p)) { hit=candidate;break; }
                node=TreeWalker.RawViewWalker.GetParent(node);
            }
            if(hit==null && !fallback) return null;
            if((hit==null || inspect) && Locate(window,p)) {
                if(hit==null && previous!=null) {
                    var same=Identify(previous.source);
                    if(same!=null && same.bounds.Contains(p)) hit=same;
                }
                if(hit==null) hit=BehindOverlay(p);
                if(hit!=null && inspect) ReadPopup(hit);
            }
            return hit;
        } catch(Exception) {
            panel=shell=null; // The sidebar may be rebuilt during scrolling or view changes.
            return null;
        }
    }
    static Usage Resolve(Usage[] items,Row r) {
        var found=Ledger.Match(items,r.kind,r.title);
        if(found==null && r.hints!=null) {
            foreach(var hint in r.hints) {
                found=Ledger.Match(items,r.kind,r.title,hint);
                if(found!=null) break;
            }
        }
        return found;
    }
    readonly Timer timer=new Timer {Interval=80};
    readonly Tip tip=new Tip();
    readonly ThemeCache themes=new ThemeCache();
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
        // An event queued during login or unlock can refer to a window that has already closed.
        callback=(h,e,w,o,c,t,m)=>Activate(GetForegroundWindow());
        hook=SetWinEventHook(3,3,IntPtr.Zero,callback,0,0,0); // foreground transitions only
        timer.Tick+=(s,e)=>Tick();
        var handle=tip.Handle;
        Activate(GetForegroundWindow());
    }
    void Activate(IntPtr hwnd) {
        if(hwnd==window && hwnd!=IntPtr.Zero) return;
        Reset();
        panel=shell=null;
        window=Codex(hwnd)?hwnd:IntPtr.Zero;
        if(window!=IntPtr.Zero) dpi=Math.Max(1,GetDpiForWindow(window)/96f);
        // Recover if Windows dropped the hook across login, suspend or a desktop switch.
        timer.Interval=window!=IntPtr.Zero?60:hook==IntPtr.Zero?1000:5000;
        timer.Enabled=true;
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
            var result=await Task.Run(()=>Ledger.Load());
            if(themes.Disabled) return;
            cache=result;
            refreshAt=clock.ElapsedMilliseconds+20000;
        } catch(Exception) {
            cache=null;
            refreshAt=clock.ElapsedMilliseconds+5000;
        } finally {
            loading=false;
            if(row!=null) checkAt=0;
        }
    }
    async void CheckTheme(long now) {
        var previous=themes.Palette;
        await themes.Check(now);
        if(previous==themes.Palette) return;
        if(previous!=null) {
            // Even a quick off/on sequence invalidates stale controls and usage.
            panel=shell=null;
            cache=null;
            refreshAt=0;
            Reset();
        } else if(row!=null) checkAt=0;
    }
    void Tick() {
        IntPtr fg=GetForegroundWindow();
        if(fg!=window || window==IntPtr.Zero) { Activate(fg); return; }
        Point p=Cursor.Position;
        long now=clock.ElapsedMilliseconds;
        if(now>=themes.NextCheck) CheckTheme(now);
        if(themes.Palette==null || themes.Disabled) return;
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
        var hit=At(p,window,row,now>=since+340);
        if(hit==null) {
            if(row!=null) Reset();
            checkAt=now+650; return;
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
        checkAt=now<since+400?since+400:now+((now-since<1200)?200:600);
        if(!loading && now>=refreshAt) Refresh();
        if(now<since+400) return;
        if(loading && cache==null) {checkAt=now+500;return;}
        if(themes.Palette==null) return;
        Usage found=cache==null?null:Resolve(cache,row);
        if(found==null) {tip.Hide();return;}
        if(GetForegroundWindow()==window && row.bounds.Contains(Cursor.Position))
            tip.Present(found,row.bounds,p,dpi,themes.Palette,true,row.native,row.title,row.age,row.chats);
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
        var nodes=root.FindAll(TreeScope.Descendants,new OrCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button),
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Hyperlink),
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.TreeItem),
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.ListItem)));
        var results=new List<string>();
        foreach(AutomationElement node in nodes) {
            Row r;
            try { r=Identify(node); }
            catch(ElementNotAvailableException) { continue; }
            catch(COMException) { continue; }
            if(r==null) continue;
            var pt=new Point(r.bounds.X+r.bounds.Width/2,r.bounds.Y+r.bounds.Height/2);
            if(!Screen.FromHandle(window).WorkingArea.Contains(pt)) continue;
            Row actual=At(pt,window,null,false);
            if(actual==null || r.title!=actual.title) continue;
            hit++;
            var match=Resolve(cache,actual);
            if(match==null) continue;
            matched++;
            if(r.kind=="project") projects++; else sessions++;
            results.Add(r.kind+" "+pt.X+" "+pt.Y);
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
            foreach(var mode in new[]{"dark","light","system"}) {
                foreach(bool systemDark in new[]{true,false}) {
                    var theme=new DesktopTheme {mode=mode};
                    bool dark=mode=="system" ? systemDark : mode=="dark";
                    var colors=new TipPalette(theme,systemDark,false);
                    if((colors.background.R<128)!=dark) Environment.Exit(1);
                    theme.light=theme.dark=new ThemeColors {surface="#888888",ink="#898989",accent="#878787"};
                    colors=new TipPalette(theme,systemDark,false);
                    if(TipPalette.Contrast(colors.background,colors.text)<4.5 ||
                       TipPalette.Contrast(colors.background,colors.secondary)<4.5 ||
                       colors.series.Any(c=>TipPalette.Contrast(colors.background,c)<3)) Environment.Exit(1);
                }
            }
            var units=new Usage {compact=true};
            if(units.Tokens(999)!="999" || units.Tokens(1000)!="1 K" ||
               units.Tokens(999995)!="1 M" || units.Tokens(376215000)!="376.22 M" ||
               units.Tokens(16739471228)!="16.74 B" || units.Tokens(1000000000000)!="1 T")
                Environment.Exit(1);
            units.compact=false;
            if(units.Tokens(1000000)!="1,000,000") Environment.Exit(1);
            var one=new Usage {kind="session",name="a long unique name"};
            var two=new Usage {kind="session",name="a long unique name 2"};
            var other=new Usage {kind="session",name=one.name,project="Studio"};
            if(Kind("sidebar-item group/folder-row")!="project" ||
               Kind("sidebar-item data-[app-action-sidebar-thread-selected=true]")!="session" ||
               Kind("sidebar-item")!=null || Ledger.Match(new[]{one,other},"session",one.name,"Studio")!=other)
                Environment.Exit(1);
            var area=new Rectangle(0,0,2560,1392);
            foreach(var box in new[]{new Rectangle(425,1013,391,108),new Rectangle(425,0,437,178),
                                     new Rectangle(425,1335,391,57)}) {
                var mouse=new Point(220,box.Top+box.Height/2);
                var placed=Tip.Place(area,new Rectangle(10,mouse.Y-20,412,40),box,mouse,1.25f);
                if(!placed.Contains(box) || !area.Contains(placed) || placed.Contains(mouse)) Environment.Exit(1);
            }
            if(Ledger.Match(new[]{one,two},"session","a long unique…")!=null ||
               Ledger.Match(new[]{one,one},"session",one.name)!=null ||
               Ledger.Match(new[]{one},"project",one.name)!=null ||
               Ledger.Match(new[]{one},"session","\u200ba long unique name")!=one ||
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
