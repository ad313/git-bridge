using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using System.Diagnostics;
using System.Runtime.InteropServices;

static class Program
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int MessageBoxW(IntPtr h, string text, string title, uint flags);
    [STAThread]
    static void Main()
    {
        try
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "scripts", "Bridge.ps1"))) dir = dir.Parent;
            if (dir == null) throw new Exception("缺少 scripts/Bridge.ps1，请使用完整发布目录。");
            Environment.CurrentDirectory = dir.FullName;
            using var runLock = new FileStream(".bridge.lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            var ui = new Dashboard();
            Application.Create().UseWin32().UseDirect2D().Run(ui.Window);
        }
        catch (Exception e)
        {
            MessageBoxW(IntPtr.Zero, e is IOException ? "无法打开运行文件，请检查目录权限及是否已运行。" + e.Message : e.Message, "GitBridge", 16);
        }
    }
    public static bool Ask(string text) => MessageBoxW(IntPtr.Zero, text, "GitBridge  ·  操作确认", 0x124) == 6;
}
class Dashboard
{
    readonly Flow f = new();
    public Window Window = new Window().Title("GitBridge   /   双机同步工作台").Resizable(1040, 810, 910, 640);
    CancellationTokenSource? running;
    bool ready;
    bool choosing;
    bool help;
    void EditConfig()
    {
        try {
            if(f.HasSession||f.Saved)throw new Exception("请先完成本轮同步");
            string path=Path.GetFullPath("config.psd1");
            var dir=Directory.CreateDirectory(Path.Combine(Flow.State,"config-backups"));
            File.Copy(path,Path.Combine(dir.FullName,$"config-{DateTime.Now:yyyyMMdd-HHmmss-fff}.psd1"));
            var p=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"notepad.exe")){UseShellExecute=false};
            p.ArgumentList.Add(path);
            Process.Start(p);
            error="配置已备份至 state/config-backups。保存后点击重新读取配置。";
        }catch(Exception e){error=Flow.Clean(e.Message);}
        Draw();
    }
    void PickNic(WiredNic? nic)
    {
        try { f.Pick(nic); choosing=false; error=""; }
        catch(Exception e){error=Flow.Clean(e.Message);}
        Draw();
    }
    string error = "";
    Label progress = new();
    const string Ink = "#162B41", Muted = "#536C81", Teal = "#00796B", Paper = "#FFFFFF", Light = "#EDF3F8";
    static Color C(string value) => Color.FromHex(value);
    static string Short(string text, int n = 62) => text.Length > n ? text[..(n - 1)] + "…" : text;
    static Label L(string text, double size = 13, string color = Ink, bool bold = false)
    {
        var l = new Label().Text(text).FontSize(size);
        l.Foreground = C(color);
        if (bold) l.Bold();
        return l;
    }
    static StackPanel Row(params Element[] items) => new StackPanel { Orientation = Orientation.Horizontal }.Spacing(12).Children(items);
    static StackPanel Col(params Element[] items) => new StackPanel().Spacing(10).Children(items);
    static Border Box(UIElement child, string background = Paper, double padding = 18)
    {
        var b = new Border().Padding(padding).Child(child);
        b.Background = C(background); b.CornerRadius = 12; return b;
    }
    static Button Btn(string text, Action click, bool primary = false)
    {
        var b = new Button().Content(text).OnClick(click).Padding(14, 8).FontSize(14);
        b.Background = C(primary ? Teal : "#E1EAF1"); b.Foreground = C(primary ? Paper : Ink); b.CornerRadius = 7;
        return b;
    }
    public Dashboard()
    {

        Window.Background = C(Light);
        Window.Loaded += () => Start(() => { f.Initialize(); ready = true; });
        Window.Closing += e =>
        {
            if (running != null) { e.Cancel = true; running.Cancel(); progress.Text = "将在当前操作结束后停止，请稍候"; return; }
            if (f.Saved) e.Cancel = !Program.Ask("网络配置尚未恢复。关闭后共享可能仍然开放。确定保留会话并退出？");
        };
    }
    void Post(Action action) => Application.Current!.Dispatcher!.BeginInvoke(action);
    void AddProbe(StackPanel list,Repo repo)
    {
        var row=Row(Btn("测试读取",()=>Start(()=>f.Probe(repo.Name,false))));
        if(repo.ServerUrl.StartsWith("https://",StringComparison.OrdinalIgnoreCase))
            row.Add(Btn("HTTPS 登录验证",()=>{
                if(Program.Ask($"使用 Git 验证 {repo.Name} 的默认分支读取权限？\n请先确认配置中的服务器地址可信。Git 可能打开登录窗口或使用系统凭据管理器。"))
                    Start(()=>f.Probe(repo.Name,true));
            }));
        list.Add(row);
        if(f.Diagnostics.TryGetValue(repo.Name,out var message))
            AddLines(list,message,message.StartsWith("读取成功")?Teal:"#98391D");
    }
    static void AddLines(StackPanel list,string message,string color)
    {
        for(int i=0;i<message.Length;i+=52)
            list.Add(L(message.Substring(i,Math.Min(52,message.Length-i)),13,color));
    }
    void Start(Action action)
    {
        if (running != null) return;
        running = new(); error = "";
        progress = L("正在执行当前步骤，请稍候…", 14, Teal, true);
        f.Report = text => Post(() => progress.Text = Short(text));
        Draw();
        Task.Run(() =>
        {
            try { action(); }
            catch (OperationCanceledException) { error = "已停止。可以继续当前步骤或执行恢复。"; }
            catch (Exception e) { error = Flow.Clean(e.Message); }
            Post(() => { running.Dispose(); running = null; Draw(); });
        });
    }
    (string name, string tip, string button, int step) Info() => f.Phase switch
    {
        "Ready" => ("准备同步", "确认角色和仓库。预检不会修改网络或仓库。", "开始预检", 1),
        "Check" => ("检查本机环境", "检查失败时，可返回并取消勾选对应仓库。", "重试预检", 1),
        "Export" when f.S.Jobs.Any(j=>j.RetryLocal) => ("准备中转镜像", "本地交换失败的仓库将复用已获取的 Hub。已完成的仓库会跳过。",
            f.S.Jobs.All(j=>j.Done||j.RetryLocal)?"仅重试本地交换":"重试未完成仓库",1),
        "Export" => ("准备中转镜像", "保持内网连接。更新选中仓库，并为本轮创建独立交换目录。", "获取服务器代码", 1),
        "Backup" => ("备份网络配置", "请在换线之前保存网卡配置。此步骤将请求 Windows 管理员权限。", "备份并校验", 1),
        "Direct" => ("请连接直连网线", f.Desktop ? "拔下内网线，连接笔记本。确认后设置直连 IP 并开启本轮共享。" : "确认台式机已就绪，接好直连网线。将设置本机直连 IP。", "已接好，配置直连", 2),
        "Waiting" => ("等待笔记本交接", "请在笔记本完成交接并恢复网络。确认后将关闭本轮共享。", "交接结束，关闭共享", 2),
        "Fetch" => ("获取台式机镜像", "通过 SMB 获取远程引用，缺失仓库将按配置初始化。登录时使用台式机专用账号。", "连接并获取", 2),
        "Deliver" => ("核对交接计划", "检查目标和提交。分叉时会执行变基，保护分支仅查看。", "确认交接", 2),
        "Recovery" => ("上次操作未完成", "检查网线和共享状态，优先处理网络恢复。", f.Desktop ? "检查并关闭共享" : "恢复网卡", 3),
        "Restoring" or "Restore" => ("恢复原网络", f.Desktop ? "请拔下直连线并接回内网，确认后恢复原网卡配置。" : "交接结果见下表。请恢复笔记本网卡，再返回台式机。", "恢复并校验", 3),
        "Review" => ("检查本轮交接", "请等待内网可用。只读取本批次文件并核验服务器状态。", "读取待上传提交", 3),
        "Upload" => ("确认服务器目标", "逐项核对目标和提交 ID。仅推送待处理项，服务器变化时将停止该项。", "确认上传", 3),
        "End" => ("本轮已结束", f.Desktop ? "请核对每个仓库的服务器结果。" : "提交交接与服务器上传分开记录，请回到台式机确认最终结果。", "返回工作台", 4),
        _ => ("需要人工检查", "会话状态异常，已停止自动操作。", "", 1)
    };
    void Draw()
    {
        var (name, tip, button, step) = Info();
        bool busy = running != null;
        var content = Col();
        var header = Row(L("GitBridge", 25, Paper, true).Width(180), L("双机同步工作台     /     WINDOWS", 13, "#B6CDE0").Width(370),
            L(!ready ? "正在载入" : f.Desktop ? "台式机    /    DESKTOP" : "笔记本    /    LAPTOP", 14, "#81E2C9", true));
        content.Add(Box(header, Ink, 20));
        if (!busy && ready && !f.HasSession)
        {
            content.Add(Row(Btn("台式机", () => { f.Role(true); choosing=false;error="";Draw(); }, f.Desktop), Btn("笔记本", () => { f.Role(false);choosing=false;error=""; Draw(); }, !f.Desktop),
                Btn("选择网卡",()=>{choosing=!choosing;Draw();}),Btn("编辑配置",EditConfig),
                Btn("重新读取配置", () => Start(() => { ready = false; f.ReadConfig(); ready = true; })),Btn("分支说明",()=>{help=!help;Draw();})));
            content.Add(L("本机有线网卡    "+Short(f.Network(),66),14,f.IsPhysical?Muted:"#98391D"));
            if(choosing||!f.IsPhysical){
                var chooser=Col(L("选择本机实际接线的网卡，按角色保存。选择不会修改 IP。",14,Ink,true));
                foreach(var nic in f.Wired){
                    bool chosen=f.Selected==nic;
                    chooser.Add(Row(Btn(chosen?"已选择":"使用此网卡",()=>PickNic(nic),chosen),
                        L(Short(nic.Name,22),14,Ink,true).Width(185),L(Short(nic.Description,48),13,Muted)));
                }
                if(f.Wired.Length==0)chooser.Add(L("未检测到物理有线网卡，请检查网卡驱动或 USB 网卡连接后重新读取配置。",13,"#98391D"));
                if(f.OverrideId!=null)chooser.Add(Btn("恢复配置文件设置  ·  "+Short(f.DefaultAdapter,32),()=>PickNic(null)));
                content.Add(Box(chooser));
            }
            if(help)content.Add(Box(Col(L("仓库与分支    /    config.psd1",15,Ink,true),
                L("在 Repos 中每个仓库写一项。DefaultBranch 是默认基准，上传来源取笔记本当前分支。"),
                L("ServerPrefix = ''    ServerIncludeUser = $false     示例    dev-test → dev-test"),
                L("ServerPrefix = 'feature'    ServerIncludeUser = $true     示例    login → feature/用户/login"),
                L("当前保护分支    "+Short(string.Join("、",f.Config.ProtectedBranches),50)+"    ·    保存后重新读取配置。",13,Teal))));
        }
        if (busy)
        {
            content.Add(Box(Col(L(ready ? name : "正在读取配置与网卡信息", 21, Ink, true), progress, Btn("在安全步骤停止", () => { running?.Cancel(); progress.Text = "已请求停止，等待当前操作结束…"; }))));
        }
        else if (ready || f.Saved)
        {
            var action = Row();
            if (button != "") action.Add(Btn(button, () => Start(() => f.Next(running!.Token)), true));
            if (f.Phase is "Upload" or "Deliver") action.Add(Btn("重新预览", () => Start(f.Replan)));
            if (f.HasSession && f.Phase is not ("End" or "Blocked" or "Restore" or "Restoring" or "Recovery"))
            {
                action.Add(Btn(f.Saved ? "停止并进入恢复" : "结束本轮", () =>
                {
                    if (Program.Ask("停止剩余操作？已交接或已上传的提交不会撤回。未上传文件将保留。")) Start(f.Abort);
                }));
            }
            action.Add(Btn("打开日志", () => { Directory.CreateDirectory(Flow.LogDir); Process.Start(new ProcessStartInfo(Flow.LogDir) { UseShellExecute = true }); }));
            var steps = Row();
            string[] titles = f.Desktop ? ["内网准备", "双机交接", "恢复与上传", "结果"] : ["环境检查", "获取与交接", "网络恢复", "结果"];
            for (int i = 1; i <= 4; i++) steps.Add(Box(L("0" + i + "    " + titles[i - 1], 13, i == step ? Paper : Muted, true).Width(165), i == step ? Teal : Light, 10));
            content.Add(Box(Col(steps, L(name, 21, Ink, true), L(tip, 14, Muted), action)));
            var list = Col(Row(L("仓库与分支", 16, Ink, true).Width(250), L(f.Saved ? "网络备份已保留" : f.S.Restored ? "网卡配置已恢复" : "未切换网络", 13, Teal),
                L(f.S.Closed ? "本轮共享已关闭" : f.Phase == "Waiting" ? "正在共享" : f.Desktop ? "" : "服务器结果待台式机确认", 13, Muted)));
            if (!f.HasSession && f.Config != null)
            {
                list.Add(Row(L("选择仓库", 12, Muted).Width(185), L("默认分支", 12, Muted).Width(100), L(f.Desktop ? "中转目录" : "工作目录", 12, Muted).Width(310), L("上传规则", 12, Muted)));
                foreach (var r in f.Config.Repos)
                {
                    var check = new CheckBox().Content(r.Name).Width(185); check.IsChecked = f.Selection.Contains(r.Name);
                    check.CheckedChanged += v => f.Selection = v == true ? f.Selection.Append(r.Name).Distinct().ToArray() : f.Selection.Where(x => x != r.Name).ToArray();
                    list.Add(Row(check, L(r.DefaultBranch, 14, Muted).Width(100), L(Short(f.Desktop ? r.Hub : r.LaptopWork, 37), 14).Width(310),
                        L(Short(r.Target(f.Config, "分支"), 25), 13, Teal)));
                    if(f.Desktop)AddProbe(list,r);
                }
            }
            else foreach (var j in f.S.Jobs)
            {
                if(j.Failed){
                    list.Add(L(j.Name,14,Ink,true));
                    AddLines(list,j.Status,"#B4412B");
                    if(j.RetryLocal){
                        AddLines(list,"服务器镜像已获取。请重试本地交换，无需重新登录。",Muted);
                        if(j.LocalDetail!=null)AddLines(list,"Git 详情（仅本机）  "+j.LocalDetail,Muted);
                    }
                    else if(ready&&f.Desktop&&f.Phase=="Export"&&f.Config?.Repos.FirstOrDefault(x=>x.Name==j.Name) is Repo failed)AddProbe(list,failed);
                }else list.Add(Row(L(j.Name, 14, Ink, true).Width(186), L(Short(j.Status, 66), 14, Teal)));
                if (j.Plan is Plan p)
                {
                    list.Add(L(Short($"       {p.Summary}    ·    基准 {p.Base}    ↑ {p.Ahead}  ↓ {p.Behind}", 72), 13, Muted));
                    for (int i = 0; i < p.Target.Length; i += 55) list.Add(L((i == 0 ? "       目标    " : "                 ") + p.Target.Substring(i, Math.Min(55, p.Target.Length - i)), 13, Ink));
                    list.Add(L("       " + p.Head, 12, Muted));
                }
            }
            content.Add(Box(list));
            if (f.Phase == "End" && f.S.Jobs.Any(x => x.Failed || !x.Done)) content.Add(Box(L("本轮仍有未完成项目，请核对上方仓库结果。", 14, "#92371D"), "#FFEDE3", 12));
        }
        else content.Add(Row(Btn("重试加载", () => Start(() => { f.Initialize(); ready = true; })),Btn("编辑配置",EditConfig)));
        if (!busy && (error != "" || f.Notice != ""))
        {
            var msg = error != "" ? error : f.Notice;
            var lines = Col();
            for (int i = 0; i < msg.Length; i += 60) lines.Add(L(msg.Substring(i, Math.Min(60, msg.Length - i)), 14, "#92371D"));
            content.Add(Box(lines, "#FFEDE3", 12));
        }
        var log = Col(L("运行记录    /    最近 6 条", 13, "#A1B7CF", true));
        foreach (string line in f.Log) log.Add(L(Short(line, 90), 13, "#E1ECF6"));
        content.Add(Box(log, "#20354A", 15));
        Window.Content = new ScrollViewer().Content(new Border().Padding(22).Child(content));
    }
}




