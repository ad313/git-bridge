using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
partial class Program
{
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    static extern int MessageBoxW(IntPtr h,string text,string title,uint flags);
    static bool Ask(string msg)=>MessageBoxW(IntPtr.Zero,msg,"GitBridge  ·  确认操作",0x124)==6;
    [STAThread]
    static void Main(string[] args){
        try{
            if(args.Length==2&&args[0] is "--direct-start" or "--direct-clean"){
                Native.Run(args[0]=="--direct-start",int.Parse(args[1]));return;
            }
            bool client=args.Contains("--client");
            if(args.Contains("--sandbox"))Store.Home=Path.Combine(AppContext.BaseDirectory,"sandbox");
            Directory.CreateDirectory(Store.Home);
            if(File.Exists(Link.FilePath))client=Link.Load()!.Client;
            Store.FileName=Path.Combine(Store.Home,client?"client.json":"server.json");
            using var guard=new FileStream(Store.FileName+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None,1,FileOptions.DeleteOnClose);
            var app=new Program(client);
            Application.Create().UseWin32().UseDirect2D().Run(app.window);
        }catch(Exception e){Environment.ExitCode=1;MessageBoxW(IntPtr.Zero,e.Message,"GitBridge 2",16);}
    }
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

    readonly Window window=new Window().Title("GitBridge 2   /   双机同步").Resizable(1060,760,940,570);
    Config cfg=File.Exists(Link.FilePath)?new Config():Store.Read();
    readonly bool client;
    string? lastCatalog;
    System.Threading.Timer? watcher;
    void RefreshCatalog(bool force=false){
        if(!client||busy||File.Exists(Link.FilePath)||page is not ("同步中心" or "仓库管理" or "分支管理"))return;
        try{
            var file=Catalog.PathFor(cfg);
            var json=File.Exists(file)?File.ReadAllText(file):"";
            if(!force&&json==lastCatalog)return;
            lastCatalog=json;
            Work(()=>{
                plans.Clear();
                var previous=cfg;
                cfg=cfg with{Projects=[]};
                if(json=="")return "等待 Server 发布仓库清单。请检查两端交换目录。";
                cfg=Catalog.Import(previous,json);
                return $"已同步 Server 清单 · {cfg.Projects.Length} 个仓库。获取镜像后再选择交接分支。";
            });
        }catch(Exception ex){plans.Clear();cfg=cfg with{Projects=[]};message=ex.Message;lastCatalog=null;Draw();}
    }
    string message="",page="同步中心";
    bool busy;
    string[] branches=[];
    Repo? draft;
    int editing=-1;
    readonly Dictionary<string,Plan> plans=new();
    readonly Dictionary<string,string> planBatch=new();
    string Active(Repo p){
        var ptr=Path.Combine(cfg.Exchange,p.Name+".active");
        return File.Exists(ptr)?File.ReadAllText(ptr):"";
    }
    readonly string log=Store.FileName+".log";
    readonly string[] pages=["同步中心","双机直连","待提交列表","连接设置","Git 与目录","仓库管理","分支管理","运行记录"];
    Program(bool isClient){
        client=isClient;
        Git.ClientOnly=client;
        if(!client&&!File.Exists(Store.FileName))page="连接设置";
        if(File.Exists(Link.FilePath))page="双机直连";
        window.Background=C(Light);
        window.Loaded+=()=>{
            Git.User=client?"":cfg.User;
            var dispatcher=Application.Current!.Dispatcher!;
            watcher=new System.Threading.Timer(_=>dispatcher.BeginInvoke(Watch),null,2000,2000);
            if(client){
                if(File.Exists(Link.FilePath))Draw();else RefreshCatalog(true);
            }else Draw();
        };
        window.Closing+=e=>{
            if(busy){e.Cancel=true;return;}
            if(File.Exists(Link.FilePath)&&Link.Load()?.Client==client){
                if(!Ask("尚有直连会话。退出将停止网络助手，收件和恢复记录将保留至下次启动。建议先在双机直连页恢复。仍要退出？")){
                    e.Cancel=true;Go("双机直连");return;
                }
            }
            watcher?.Dispose();
        };
    }
    void Go(string p){page=p;message="";draft=null;branches=[];Draw();}
    bool interrupted;
    void Watch(){
        if(busy)return;
        try{
            if(!File.Exists(Link.FilePath)){interrupted=false;RefreshCatalog();return;}
            var link=Link.Load()!;
            if(link.Client!=client){
                if(page!="双机直连"){page="双机直连";Draw();}
                return;
            }
            if(link.Phase is "Connected" or "Active" && !Native.Marked(link)&&!interrupted){
                interrupted=true;online=false;plans.Clear();page="双机直连";
                message="直连已中断，原文件保留。请先执行恢复，再接回原网络。";Draw();
            }
        }catch(Exception e){message=e.Message;page="双机直连";Draw();}
    }
    void Work(Func<string> job){
        if(busy)return;
        if(File.Exists(Link.FilePath)&&Link.Load()!.Client!=client){Go("双机直连");return;}
        busy=true;message="正在处理，请稍候…";Draw();
        Task.Run(()=>{
            string result;
            try{result=job();}
            catch(Exception ex){result="未完成 · "+ex.Message;}
            try{File.AppendAllText(log,DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")+"  "+Regex.Replace(result,@"https?://\S+","[地址]")+Environment.NewLine);}catch{result+="  无法写入日志";}
            Application.Current!.Dispatcher!.BeginInvoke(()=>{message=result;busy=false;Draw();});
        });
    }
    void Save(Config c,string next)=>Work(()=>{
        if(client)c=c with{User="",Projects=c.Work==cfg.Work?c.Projects:[]};
        Store.Save(c);cfg=c;Git.User=c.User;page=next;draft=null;plans.Clear();
        if(client)lastCatalog=null;else Catalog.Publish(c);
        return "设置已保存";
    });
    static TextBox Input(string s,int size=455)=>new TextBox{Text=s}.Width(size);
    static StackPanel Field(string title,UIElement box)=>Row(L(title,14,Muted).Width(126),box);
    static ComboBox Choose(string[] names,int index,int size=450){
        var box=new ComboBox().ItemsSource(ItemsView.Create(names)).Width(size);
        box.SelectedIndex=index;return box;
    }
    StackPanel Folder(string label,TextBox input)=>Row(Field(label,input),Btn("浏览",()=>{
        var folder=FileDialog.SelectFolder(new FolderDialogOptions{Owner=window,Title=label});
        if(!string.IsNullOrEmpty(folder))input.Text=folder;
    }));
    void Draw(){
        var locked=File.Exists(Link.FilePath);
        var menu=Col(L("GitBridge",24,Paper,true).Width(153),L("2.0    /    PREVIEW  03",12,"#9FBDD1"),L(" ",8));
        var area=Col(L(page,23,Ink,true),L((client?"笔记本  /  CLIENT":"台式机  /  SERVER")+(locked?"     ·     直连会话，结束后请恢复网络":"     ·     本地工作区"),14,Teal,true));
        if(!busy){
            foreach(var p in pages){
                if(client&&p=="待提交列表")continue;
                if(locked&&p is not ("双机直连" or "运行记录")&&!(client&&online&&p is "同步中心" or "分支管理" or "仓库管理"))continue;
                menu.Add(Btn(client&&p=="Git 与目录"?"本地目录":client&&p=="仓库管理"?"Server 清单":p,()=>Go(p),p==page).Width(152));
            }
            menu.Add(L(" ",8));
            if(!locked)menu.Add(Btn(client?"打开台式机端":"打开笔记本端",()=>{
                var info=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false};
                if(!client)info.ArgumentList.Add("--client");
                if(Environment.GetCommandLineArgs().Contains("--sandbox"))info.ArgumentList.Add("--sandbox");
                Process.Start(info);
            }));
        }
        if(message!="")foreach(var line in message.Chunk(48))area.Add(L(new string(line),13,message.StartsWith("未完成")?"#B03719":Teal));
        var body=Col();body.Width(722);
        if(!busy)try{
            switch(page){
                case "双机直连":DirectPage(body);break;
                case "待提交列表":Pending(body);break;
                case "连接设置":Network(body);break;
                case "Git 与目录":Paths(body);break;
                case "仓库管理":Projects(body);break;
                case "分支管理":Branch(body);break;
                case "同步中心":Sync(body);break;
                default:
                    body.Add(Btn("打开数据目录",()=>Process.Start(new ProcessStartInfo(Store.Home){UseShellExecute=true})));
                    if(File.Exists(log))foreach(var line in File.ReadLines(log).TakeLast(30).Reverse())body.Add(L(Short(line,73)));
                    break;
            }
        }catch(Exception e){body.Add(L(Short(e.Message),13,"#B03719"));}
        area.Add(Box(body));
        window.Content=new ScrollViewer().Content(new Border().Padding(20).Child(Row(Box(menu,Ink),area)));
    }
    void Network(StackPanel body){
        var nics=Store.Nics();
        var names=nics.Select(x=>x.Name+"   ·   "+x.Description+"   ·   "+x.OperationalStatus).ToArray();
        var nic=Choose(["暂不选择网卡",..names],Array.FindIndex(nics,x=>x.Id==cfg.Adapter)+1);
        var server=Input(cfg.ServerIP);var laptop=Input(cfg.ClientIP);
        var share=Input(cfg.Share);var account=Input(cfg.Account);
        body.Add(L("01   选择本机有线网卡",16,Ink,true));
        body.Add(Row(Field("物理网卡",nic),Btn("刷新",Draw)));
        if(cfg.Adapter!=""&&nic.SelectedIndex==0)body.Add(L("原网卡不可用，请重新选择",14,"#AB3917"));
        foreach(var n in nics)body.Add(L(n.Name+"    "+string.Join("  ",n.GetIPProperties().UnicastAddresses.Where(x=>x.Address.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork).Select(x=>x.Address)),13,Muted));
        body.Add(L("02   双机直连参数   /   保存后在“双机直连”中启动，两端使用同一普通共享账号",15,Ink,true));
        body.Add(Field("台式机 IPv4",server));body.Add(Field("笔记本 IPv4",laptop));
        body.Add(Field("共享名称",share));body.Add(Field("Windows 账号",account));
        body.Add(Btn(client?"保存并设置目录":"保存并设置 Git",()=>Save(cfg with{Adapter=nic.SelectedIndex>0?nics[nic.SelectedIndex-1].Id:"",ServerIP=server.Text.Trim(),ClientIP=laptop.Text.Trim(),Share=share.Text.Trim(),Account=account.Text.Trim()},"Git 与目录"),true));
    }
    void Paths(StackPanel body){
        var root=Input(cfg.Root);var work=Input(cfg.Work);var exchange=Input(cfg.Exchange);
        if(client){
            body.Add(L("Client 只连接交换目录，无需登录 Git 服务器。",14,Teal));
            body.Add(Folder("本机工作根",work));body.Add(Folder("交换目录",exchange));
            body.Add(Btn("保存并同步清单",()=>Save(cfg with{Work=work.Text.Trim(),Exchange=exchange.Text.Trim()},"同步中心"),true));
            return;
        }
        var url=Input(cfg.Base);var user=Input(cfg.User);var protect=Input(string.Join(",",cfg.ProtectedBranches));
        body.Add(L("使用本机 Git 凭据，账号提示可留空。仓库地址和目录以仓库页保存的值为准。",13,Muted));
        body.Add(Field("Git 基地址",url));body.Add(Field("登录账号提示",user));body.Add(Field("保护分支",protect));
        body.Add(Folder("Hub 根目录",root));body.Add(Folder("交换目录",exchange));
        body.Add(Row(Btn("保存并管理仓库",()=>Save(cfg with{Root=root.Text.Trim(),Work=work.Text.Trim(),Exchange=exchange.Text.Trim(),Base=url.Text.Trim(),User=user.Text.Trim(),ProtectedBranches=protect.Text.Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)},"仓库管理"),true),
            Btn("检测 Git",()=>Work(()=>Git.Run("","--version")))));
    }
    void Projects(StackPanel body){
        if(client){
            body.Add(Btn("重新同步 Server 清单",()=>RefreshCatalog(true)));
            foreach(var p in cfg.Projects){
                body.Add(L(p.Name+"   ·   默认 "+p.DefaultBranch,15,Ink,true));
                body.Add(L("上传规则   "+(p.Destination==""?"同名分支":p.Destination),14,Muted));
                foreach(var b in p.Download!)body.Add(L(b));
                body.Add(L(Short(p.LaptopWork,80),13,Teal));
            }
            return;
        }
        if(draft==null){
            body.Add(Btn("＋  添加仓库",()=>{editing=-1;branches=[];draft=new("git-bridge","","main","",false,"","");Draw();},true));
            foreach(var p in cfg.Projects){
                body.Add(Row(L(p.Name,16,Ink,true).Width(190),L(p.DefaultBranch,14,Teal).Width(160),
                    Btn("编辑",()=>{editing=Array.IndexOf(cfg.Projects,p);draft=p;branches=p.Download??[];Draw();}),
                    Btn("移除",()=>{if(Ask("仅移除配置，保留本地文件？"))Save(cfg with{Projects=cfg.Projects.Where(x=>x!=p).ToArray()},page);})));
                body.Add(L(Short(p.ServerUrl,85),13,Muted));
            }
            return;
        }
        var d=draft;var name=Input(d.Name);var url=Input(d.ServerUrl);var hub=Input(d.Hub);var work=Input(d.LaptopWork);
        var target=Input(d.Destination);var def=Input(d.DefaultBranch);
        var cb=Choose(branches,Array.IndexOf(branches,d.DefaultBranch));
        var checks=branches.Select(x=>new CheckBox{IsChecked=d.Download?.Contains(x)==true}.Content(x)).ToArray();
        Repo Build(){
            var n=name.Text.Trim();var b=cb.SelectedIndex<0?def.Text.Trim():branches[cb.SelectedIndex];
            return d with{Name=n,ServerUrl=Config.Address(cfg.Base,n,url.Text.Trim()),DefaultBranch=b,Destination=target.Text.Trim(),
                Download=branches.Where((x,i)=>checks[i].IsChecked==true).Append(b).Distinct().ToArray(),
                Hub=hub.Text.Trim()==""?Path.Combine(cfg.Root,n+".git"):hub.Text.Trim(),
                LaptopWork=work.Text.Trim()==""?Path.Combine(cfg.Work,n):work.Text.Trim()};
        }
        void Probe(bool login){
            try{draft=Build();}catch(Exception e){message=e.Message;Draw();return;}
            Work(()=>{try{Git.Interactive=login;branches=Git.Branches(draft.ServerUrl,out var head);
                if(branches.Length==0)throw new Exception("没有可读分支");
                if(!branches.Contains(draft.DefaultBranch))draft=draft with{DefaultBranch=head};
                return $"读取成功，共 {branches.Length} 个分支。尚未验证写入权限。";
            }finally{Git.Interactive=false;}});
        }
        body.Add(Field("仓库名称",name));body.Add(Field("完整地址（可空）",url));
        body.Add(Row(Btn("读取分支",()=>Probe(false)),Btn("登录并读取",()=>Probe(true)),L("地址留空时使用基地址和仓库名",13,Muted)));
        body.Add(Field("默认分支",branches.Length==0?def:cb));
        body.Add(Field("上传目标（可空）",target));
        if(branches.Length>0){
            var choices=Choose(branches,-1,330);
            body.Add(Row(Field("已有目标",choices),Btn("填入目标",()=>{if(choices.SelectedIndex>=0)target.Text=branches[choices.SelectedIndex];})));
        }
        body.Add(Folder("Hub（可空）",hub));
        body.Add(L("勾选额外下载的分支。默认分支始终包含，上传目标留空时使用同名分支。",13,Muted));
        foreach(var check in checks)body.Add(check);
        body.Add(Row(Btn("保存仓库",()=>{
            try{var p=Build();var list=cfg.Projects.ToList();if(editing<0)list.Add(p);else list[editing]=p;
            Save(cfg with{Projects=list.ToArray()},"同步中心");}catch(Exception ex){message=ex.Message;Draw();}
        },true),Btn("取消",()=>Go(page))));
    }

    void Branch(StackPanel body){
        if(cfg.Projects.Length==0)body.Add(Btn("先添加仓库",()=>Go("仓库管理")));
        foreach(var p in cfg.Projects){
            body.Add(L(p.Name,16,Ink,true));
            var w=p.LaptopWork;
            if(!client||!Directory.Exists(Path.Combine(w,".git"))){
                body.Add(L("下载范围    "+Short(string.Join("  ",p.Download??[])),14,Muted));continue;
            }
            var local=Git.Local(w);
            var active=Git.Run(w,"branch","--show-current");
            var select=Choose(local,Array.IndexOf(local,active));
            body.Add(Field("本地分支",select));
            body.Add(L("当前检出   "+active,14,Teal));
            body.Add(Row(Btn("预览交接",()=>{
                if(select.SelectedIndex<0)return;
                var r=p with{Source=local[select.SelectedIndex]};
                Work(()=>{
                    plans.Remove(p.Name);
                    var batch=Active(p);
                    if(!Guid.TryParseExact(batch,"N",out _)||!File.Exists(Path.Combine(cfg.Exchange,batch,"fetched")))throw new Exception("请先获取当前批次镜像");
                    var plan=Git.Preview(cfg,r);
                    var refs=File.ReadAllLines(Path.Combine(cfg.Exchange,batch,p.Name+".refs"));
                    if(!refs.Contains(plan.BaseId+" refs/heads/server/"+plan.Base))throw new Exception("基线不在当前镜像，请重新准备");
                    planBatch[p.Name]=batch;plans[p.Name]=plan;return plan.Describe+"   "+plan.Head;
                });
            },true),Btn("切换分支",()=>{
                if(select.SelectedIndex<0)return;
                var b=local[select.SelectedIndex];
                if(Ask($"在 {w} 切换到 {b}？"))Work(()=>{Git.Inspect(p);Git.CheckBranch(b);plans.Clear();return Git.Run(w,"switch","--",b)+"已切换";});
            }),Btn("快进当前分支",()=>{
                if(cfg.ProtectedBranches.Contains(active,StringComparer.OrdinalIgnoreCase)){message="保护分支禁止快进";Draw();return;}
                if(Ask($"将 {w} 的 {active} 快进至同名跟踪分支？"))Work(()=>{
                    if(Git.Inspect(p)!=active)throw new Exception("当前分支已变化");
                    var batch=Active(p);
                    if(!Guid.TryParseExact(batch,"N",out _)||!File.ReadAllLines(Path.Combine(cfg.Exchange,batch,p.Name+".refs")).Contains(Git.Run(w,"rev-parse","refs/remotes/bridge/"+active)+" refs/heads/server/"+active))throw new Exception("分支不在当前镜像");
                    plans.Clear();return Git.Run(w,"merge","--ff-only","refs/remotes/bridge/"+active);});
            })));
            var newName=Input("",300);
            body.Add(Row(newName,Btn("从当前提交新建分支",()=>{
                var b=newName.Text.Trim();
                if(Ask($"在 {w} 创建并切换至 {b}？"))Work(()=>{Git.Inspect(p);Git.CheckBranch(b);plans.Clear();Git.Run(w,"switch","-c",b);return "已切换至 "+b;});
            })));
            if(plans.TryGetValue(p.Name,out var plan)){
                if(plan.Behind>0){
                    body.Add(L(plan.Ahead>0?"双方都有新提交。请在本机 Git 工具中合并以下跟踪分支，解决冲突并提交。":"本地落后，请先更新本地分支。",14,"#AB3917"));
                    body.Add(L("切换至 "+plan.Branch+"   ·   整合 refs/remotes/bridge/"+plan.Base,14,Ink,true));
                    body.Add(Btn("打开工作目录",()=>Process.Start(new ProcessStartInfo(w){UseShellExecute=true})));
                }else body.Add(Btn("返回同步中心并核对交接",()=>Go("同步中心")));
            }
        }
    }
    void Sync(StackPanel body){
        body.Add(L(client?"自动接收 Server 清单。交接仅写入收件箱，不会推送上游。":"复核不会推送。请在待提交列表核对目标并手动确认。",14,Muted));
        BatchBar(body);
        if(!client&&cfg.Projects.Length==0)body.Add(Btn("添加第一个仓库",()=>Go("仓库管理"),true));
        foreach(var p in cfg.Projects){
            var pointer=Path.Combine(cfg.Exchange,p.Name+".active");
            var batch=File.Exists(pointer)?File.ReadAllText(pointer):"";
            if(batch!=""&&!Guid.TryParseExact(batch,"N",out _))throw new Exception("批次标识无效");
            var folder=Path.Combine(cfg.Exchange,batch);
            body.Add(Row(Tick(p),L(p.Name+"    /    "+p.DefaultBranch,17,Ink,true)));
            if(status.TryGetValue(p.Name,out var state))body.Add(L(Short(state,76),13,state.StartsWith("失败")?"#AB3917":Teal));
            body.Add(L(Short(client?p.LaptopWork:p.ServerUrl,80),13,Muted));
            if(batch!="")body.Add(L("当前批次    "+batch,13,Teal));
            if(!client){
                void Export(bool retry){
                    if(!retry&&batch!=""&&!Ask("开始新批次？请先确认上一批已结束，历史目录将保留。"))return;
                    Work(()=>{
                        cfg.Validate();plans.Clear();
                        Transfer.Export(cfg,p,retry);
                        return "镜像已核对，请打开笔记本端获取";
                    });
                }
                var actions=Row(Btn("获取服务器代码",()=>Export(false),true));
                if(batch!=""&&File.Exists(Path.Combine(folder,p.Name+".refs"))&&!File.Exists(Path.Combine(folder,"ready")))actions.Add(Btn("仅重试本地交换",()=>Export(true)));
                if(batch!=""&&File.Exists(Path.Combine(folder,"ready")))actions.Add(Btn("复核交接",()=>Work(()=>{
                    cfg.Validate();plans.Clear();var plan=Git.Receive(cfg,p,folder,batch);
                    if(plan==null)return "本批暂无交接包";planBatch[p.Name]=batch;plans[p.Name]=plan;return plan.RemoteId==plan.Head?"上游已包含该提交":"复核完成，尚未推送。请核对目标和提交";
                })));
                body.Add(actions);
            }else if(batch!=""&&File.Exists(Path.Combine(folder,"ready"))){
                body.Add(Row(Btn("获取镜像",()=>{
                    if(Ask("更新跟踪引用，空目录将初始化并检出 "+p.DefaultBranch+"\n"+p.LaptopWork))Work(()=>{
                        cfg.Validate();plans.Clear();
                        if(File.ReadAllText(Path.Combine(folder,"ready"))!=p.ServerUrl)throw new Exception("两端仓库地址不一致");
                        Git.Refresh(p,folder);Store.Write(Path.Combine(folder,"fetched"),batch);return "已获取，请到分支管理选择交接源";
                    });
                },true),Btn("选择交接分支",()=>Go("分支管理"))));
            }else body.Add(L("等待台式机准备镜像",14,Muted));
            if(batch!=""&&planBatch.GetValueOrDefault(p.Name)==batch&&plans.TryGetValue(p.Name,out var plan)){
                body.Add(L(plan.Describe,14,plan.Behind>0?"#AB3917":Ink,true));body.Add(L(plan.Head));
                if(plan.Ahead>0&&plan.Behind>0)body.Add(L("分支分叉，有冲突风险。请在外部 Git 工具中整合后重新预览。",14,"#AB3917"));
                if(!plan.Protected&&plan.Behind==0&&plan.Ahead>0)body.Add(Btn(client?"仅交给 Server":"手动提交到 Git 服务器",()=>{
                    if(!Ask($"{p.ServerUrl}\n{plan.Branch} → {plan.Target}\n{plan.Head}\n"+(client?"写入交接包？":"确认推送到实际 Git 服务器？")))return;
                    Work(()=>{
                        if(File.ReadAllText(pointer)!=batch||File.ReadAllText(Path.Combine(folder,"ready"))!=p.ServerUrl)throw new Exception("批次或地址已变更");
                        if(client)return HandOff(p,plan,batch);
                        return Push(p,plan,batch);
                    });
                },true));
            }
        }
        body.Add(Btn("刷新批次",()=>{plans.Clear();if(client&&!online)RefreshCatalog(true);else Draw();}));
    }
}

