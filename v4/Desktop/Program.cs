using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using Bridge;
using System.Runtime.InteropServices;
using System.Diagnostics;
using static Bridge.Wire;
namespace BridgeDesktop;
static class Program
{
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    static extern int MessageBoxW(IntPtr owner,string text,string title,uint flags);
    [STAThread] static void Main()
    {
        try{
            var home=Path.Combine(AppContext.BaseDirectory,"profile");
            var roleFile=Path.Combine(AppContext.BaseDirectory,"role.txt");
            if(!File.Exists(roleFile)){
                int choice=MessageBoxW(0,"此安装目录固定为台式机吗？「是」为台式机，「否」为笔记本，取消退出。","首次设置",35);
                if(choice!=6&&choice!=7)return;
                File.WriteAllText(roleFile,choice==6?"D":"L");
            }
            var role=File.ReadAllText(roleFile).Trim();
            Check(role is "D" or "L");
            using var session=new Session(home,false,role);
            var window=new Window().Title("GitBridge 4").Resizable(940,760,780,560);
            new Views(window,session).Home();
            Application.Create().UseWin32().UseDirect2D().Run(window);
        }catch(Exception e){
            Environment.ExitCode=1;
            MessageBoxW(0,e is IOException?"请检查是否已运行，或检查状态目录权限。":e.Message,"GitBridge 4",16);
        }
    }
}
sealed partial class Views(Window window,Session session)
{
    internal Action<string,Element[]>? Rendered;
    internal Action<string,Button>? Bound;
    internal Func<string,string?>? PickFolder;
    Exchange X=>session.Service;
    string Role=>session.Desktop?"台式机":"笔记本";
    static string Short(string id)=>id[..Math.Min(10,id.Length)];
    static string Size(long bytes)=>bytes>=1048576?$"{bytes/1048576d:N2} MiB":bytes>=1024?$"{bytes/1024d:N2} KiB":$"{bytes} B";
    static Label T(string s,int n=14)=>new Label{TextWrapping=TextWrapping.Wrap}.Text(s).FontSize(n);
    static Label Accent(string s,int n=15)=>new Label{TextWrapping=TextWrapping.Wrap,Foreground=Color.FromHex("#08786D")}.Text(s).FontSize(n).Bold();
    static StackPanel Row(params Element[] e)=>new StackPanel{Orientation=Orientation.Horizontal}.Spacing(10).Children(e);
    static TextBox Input(string s="",int width=400)=>new TextBox{Text=s}.Width(width);
    static CheckBox Tick(string s,bool selected=false)=>new CheckBox{IsChecked=selected}.Content(s);
    static Border Card(params Element[] e)=>new Border{CornerRadius=9,BorderThickness=1,BorderBrush=Color.FromHex("#CDDBD9")}
        .Padding(16).Child(new StackPanel().Spacing(9).Children(e));
    Button B(string text,Action action,bool primary=false){
        var btn=new Button{CornerRadius=6}.Content(text).Padding(14,8).FontSize(14).OnClick(()=>Safe(action));
        if(primary){btn.Background=Color.FromHex("#096F65");btn.Foreground=Color.FromHex("#FFFFFF");}
        Bound?.Invoke(text,btn);return btn;
    }
    void Safe(Action act){try{act();}catch(Exception e){Error(e);}}
    void Error(Exception e)=>Page("操作未完成",T(e.Message),T("请核对文件、分支和工作区状态。若存在未完成的读写，请重新启动以恢复。"),B("返回概览",Home));
    void Page(string title,params Element[] e){
        Rendered?.Invoke(title,e);
        window.Title("GitBridge 4  ·  "+Role+"  ·  "+title);
        window.Content=new ScrollViewer().Content(new Border().Padding(28).Child(new StackPanel().Spacing(16).Children([
            Row(Accent("GitBridge   /   04",18),T(Role+"    ·    独立设备    /    不连接公司网络")),
            T(title,26).Bold(),..e])));
    }
    void View(string title,params Element[] e)=>Page(title,[Row(B("‹  概览",Home),B("同步历史",()=>History()),B("流量与存储",Storage)),..e]);
    async void Run<TValue>(Func<TValue> work,Action<TValue> done){
        var dispatcher=Application.Current!.Dispatcher!;
        Page("正在核对数据",T("请等待本次操作完成。"));
        try{var value=await Task.Run(work);dispatcher.BeginInvoke(()=>Safe(()=>done(value)));}
        catch(Exception e){dispatcher.BeginInvoke(()=>Error(e));}
    }
    void Act(Action action,string message)=>Run(()=>{action();return message;},Done);
    void Done(string message)=>View("操作结果",Card(Accent(message,18)),B("返回概览",Home,true));
    string? Folder(string title)=>PickFolder?.Invoke(title)??FileDialog.SelectFolder(new FolderDialogOptions{Owner=window,Title=title});
    void Pick(){
        var path=FileDialog.OpenFile(new OpenFileDialogOptions{Owner=window,Title="打开来自另一角色的 .gbx 文件"});
        if(!string.IsNullOrEmpty(path)) Open(path);
    }
    void Pairing(){
        Page("设备配对与项目授权",T("本机公钥指纹"),T(session.Fingerprint),
            T(session.Ready&&!session.Desktop&&session.Config.Projects.Count==0?"已信任台式机。请导出应答交给台式机，待对方导入并添加项目后，再在此导入项目授权。":session.Ready?"已配对。台式机添加项目后重新导出授权文件，由笔记本导入。":
                session.Desktop?"先导出邀请，在笔记本核验后导回笔记本的应答文件。":"导入台式机邀请，核验后导出应答交给台式机。"),
            Row(B(session.Desktop?(session.Ready?"导出项目授权":"导出邀请"):"导出应答",()=>{if(Folder("导出到") is string folder){
                var path=session.ExportCard(folder);
                Page("已导出",T(path),B("返回",Pairing));}}),
            B(session.Desktop?"导入应答":session.Ready?"导入项目授权":"导入邀请",()=>{
                var path=FileDialog.OpenFile(new OpenFileDialogOptions{Owner=window,Title="选择对方 .gbpair"});
                if(string.IsNullOrEmpty(path))return;
                var fp=session.ImportCard(path);
                Page("核对对方公钥",T("请在另一台设备的配对页逐字核对完整指纹。"),T(fp),
                    Row(B("一致，确认导入",()=>{var first=!session.Ready;
                    session.ImportCard(path,fp);
                    if(first&&!session.Desktop) Pairing(); else Home();},true),B("取消",Pairing)));
            },true)),session.Ready?B("返回概览",Home):T("配对后开放离线同步。"));
    }
    internal void Home(){
        if(!session.Ready){Pairing();return;}
        var s=X.ReadState();
        var pending=s.Tasks.Values.Count(t=>t.Status=="pending");
        var unknown=s.Tasks.Values.Count(t=>t.Status=="unknown");
        var cards=new List<Element>();
        foreach(var p in session.Config.Projects){
            var id=p.Id;
            bool bound=s.Bindings.TryGetValue(id,out var bind);
            var branches=p.Rule.Branches;
            var tips=branches.Where(b=>s.Tips.ContainsKey(id.ToString("N")+"/"+b)).ToArray();
            var actions=new List<Element>();
            if(session.Desktop) actions.Add(B("更新快照",()=>Act(()=>X.Refresh(id,branches),"已刷新本机模拟上游")));
            else if(!bound){
                actions.Add(B("绑定已有仓库",()=>ChoosePath(p,null)));
                foreach(var b in tips) actions.Add(B("首次获取  "+b,()=>ChoosePath(p,b)));
            }else{
                actions.Add(B("检查更新与交接",()=>Run(()=>X.Preview(id),UpdatePage),true));
                foreach(var b in branches) actions.Add(B("声明已有版本  "+b,()=>Act(()=>X.Advertise(id,b),"已加入版本声明，请导出消息包")));
            }
            string info=session.Desktop?string.Join("  /  ",branches):"已入库 "+tips.Length+" 个分支    ·    "+(bound?"已绑定，检查更新可核对领先与落后":"等待绑定或首次获取");
            cards.Add(Card([Accent(p.Name+"    ·    "+(p.Rule.Writes?.Length>0?"允许指定交接":"只读"),17),T(info),T(bind==null?"请选择本机工作目录":"目录   "+Path.GetFileName(bind.Path)),T(session.Desktop?"已获准的写入目标    "+(p.Rule.Writes is {Length:>0} routes?string.Join("   /   ",routes.Select(r=>r.Source+" → "+r.Target)):"无"):string.Join("    ",tips.Select(b=>{var k=id.ToString("N")+"/"+b;return b+"   "+Short(s.Tips[k])+(s.Applied.GetValueOrDefault(k)==s.Tips[k]?"  已应用":"  待检查");}))),..actions.Chunk(3).Select(a=>Row(a))]));
        }
        if(cards.Count==0) cards.Add(Card(Accent("从本机模拟仓库开始",18),T("台式机添加测试裸库后，通过设备配对页导出项目授权。笔记本先导入授权，再打开离线包。")));
        Page(Role+"概览",[
            Row(B("打开离线包",Pick,true),B("导出离线包",Export),B("同步历史",()=>History()),B("流量与存储",Storage),session.Testing?B("切换到"+(session.Desktop?"笔记本":"台式机"),()=>{session.Switch(session.Desktop?"L":"D");Home();}):B("设备配对",Pairing)),
            Card(Accent($"待发送消息  {s.Queue.Count}       待复核  {pending}       结果未知  {unknown}       缺前置  {s.Queue.Count(a=>a.Kind=="missing")}",17),
            Row(B("导出回执与补包请求",()=>Prepare([])),session.Desktop?B("复核推送",Tasks):B("查看异常",()=>History(true)),B("已导出文件",Outbox))),
            Row(T($"项目   {session.Config.Projects.Count}",19).Bold(),session.Desktop?B("添加项目",Add):T("已入库的版本不会自动修改工作区。")),
            ..cards]);
    }
    void Add(){
        var name=Input();var dir=Input("",480);var branches=Input("main");var map=Input();
        View("添加模拟项目",T("仅使用专用本机测试裸库。请勿选择正式仓库。"),T("项目名称"),name,T("模拟上游目录"),Row(dir,B("浏览",()=>{if(Folder("选择本机裸库") is string f) dir.Text=f;})),
            T("允许下发的分支，用英文逗号分隔"),branches,T("允许交接的映射，留空只读。示例  dev,dev>test"),map,
            B("确认绑定并更新快照",()=>{var v=(name.Text.Trim(),dir.Text.Trim(),branches.Text,map.Text);Act(()=>session.Add(v.Item1,v.Item2,v.Item3,v.Item4),"已绑定并获取快照");},true));
    }
    void ChoosePath(Project p,string? branch){
        if(Folder(branch==null?"选择已有工作仓库":"选择空目录") is not string path)return;
        View(branch==null?"确认绑定":"确认首次获取",T(p.Name+"   "+branch),T(path),B("确认",()=>Act(()=>{
            if(branch==null) X.Bind(p.Id,path,true);else X.Checkout(p.Id,path,branch);
        },"工作目录已就绪"),true));
    }
    internal void UpdatePage(Update u){
        var p=session.Config.Projects.Single(p=>p.Id==u.Project);
        var actions=new List<Element>();
        if(u.Ahead==0&&u.Behind>0) actions.Add(B("确认快进",()=>Act(()=>X.Advance(u),"工作区已快进"),true));
        if(u.Ahead>0&&u.Behind==0)foreach(var r in p.Rule.Writes??[])
            if(r.Source==u.Branch) actions.Add(B("预览交接至 "+r.Target,()=>Run(()=>X.PreviewDelivery(p.Id,r.Target),Delivery)));
        View("工作区检查",[Card(Accent(p.Name+"   /   "+u.Branch,18),T($"本地独有  {u.Ahead}     上游独有  {u.Behind}",17),
            T($"本地  {u.Before}\n已入库  {u.After}")),
            T(u.Ahead*u.Behind>0?"双方已分叉，请在 IDE 中处理。":actions.Count==0?"已同步或未配置可用的交接目标。":"请核对后继续。"),..actions]);
    }
    Element Scope(Guid id,string[] ids)=>Card([T($"完整目标范围   {ids.Length} 条").Bold(),..ids.Select(o=>B(o,()=>Detail(id,o)))]);
    void Delivery(Handoff h){
        var cross=Tick("我已核对跨分支交接");
        View("交接预览",T($"{session.Name(h.Project)}   {h.Source} → {h.Target}    本地新增 {h.Local.Length} 条"),Scope(h.Project,h.Scope),
            h.Source==h.Target?T("同名分支"):cross,B("确认交接并试算",()=>{bool ok=cross.IsChecked==true;Run(()=>X.Deliver(h,true,ok),DraftPage);},true));
    }
    internal void Tasks(){
        View("复核推送",[T("只写入已绑定的本机模拟裸库。结果未知时请先核实。"),
            ..X.ReadState().Tasks.Values.Reverse().Select(t=>Card(Accent($"{session.Name(t.Project)}    {t.Source} → {t.Target}    {Status(t.Status)}"),T(t.Tip),
            t.Status=="unknown"?B("核实结果",()=>Run(()=>X.Resolve(t.Id),v=>Done(Status(v)))):t.Status=="pending"?Row(B("核对提交范围",()=>Run(()=>X.InspectTask(t.Id),r=>ReviewPage(t,r))),B("取消或替代",()=>Cancel(t))):T(t.Reason??Status(t.Status))))]);
    }
    void Cancel(Transfer t){
        var reason=Input();
        Button Choice(string label,Guid? other)=>B(label,()=>{var text=reason.Text;Act(()=>X.Cancel(t.Id,text,other),"任务已处理");});
        View("取消或替代",[T(t.Tip),T("填写原因后选择操作"),reason,Choice("确认取消",null),
            ..X.ReadState().Tasks.Values.Where(a=>a.Id!=t.Id&&a.Project==t.Project&&a.Target==t.Target&&a.Status=="pending").Select(a=>Choice("替换为 "+a.Tip,a.Id))]);
    }
    void ReviewPage(Transfer t,Review r){
        if(r.Status=="included"){Done("上游已包含该提交");return;}
        var cross=Tick("我已核对跨分支目标");
        View("复核写入",T($"{session.Name(t.Project)}    {r.Source} → {r.Target}    本地新增 {r.Local.Length} 条"),T("当前目标  "+r.Old),
            Scope(t.Project,r.Scope),r.Source==r.Target?T("同名分支"):cross,
            B("确认写入模拟裸库",()=>{var ok=cross.IsChecked==true;Run(()=>X.Push(r,true,ok),v=>Done(Status(v)));},true));
    }
}


