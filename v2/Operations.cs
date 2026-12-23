using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using System.Diagnostics;

partial class Program
{
    bool online;
    readonly Dictionary<string,string> status=new();
    readonly HashSet<string> excluded=new(StringComparer.OrdinalIgnoreCase);
    Repo[] Selected()=>cfg.Projects.Where(p=>!excluded.Contains(p.Name)).ToArray();
    CheckBox Tick(Repo p){
        var check=new CheckBox().Content("选择");
        check.IsChecked=!excluded.Contains(p.Name);
        check.CheckedChanged+=v=>{if(v==true)excluded.Remove(p.Name);else excluded.Add(p.Name);};
        return check;
    }
    void DirectPage(StackPanel b){
        var link=Link.Load();
        if(link==null){
            b.Add(L("01   准备并备份     →     02   换线直连     →     03   关闭与恢复",16,Ink,true));
            b.Add(L("网卡    "+(Store.Nics().FirstOrDefault(x=>x.Id==cfg.Adapter)?.Name??"尚未选择")+"     ·     "+cfg.ServerIP+"  ↔  "+cfg.ClientIP));
            b.Add(L("共享    "+cfg.Share+"     ·     Server 专用本地账户    "+cfg.Account));
            b.Add(L("仅在本机控制台使用。需要同一管理员用户授权，直连前先断开其他网络。",14,"#AB3917"));
            b.Add(L("只添加临时 /24 地址，保留原有 DHCP、静态地址、网关及 DNS。",14,Muted));
            if(!client){
                b.Add(L("先在同步中心获取代码，再选择本轮允许读取的仓库。",14,Teal));
                foreach(var p in cfg.Projects)b.Add(Row(Tick(p),L(p.Name)));
            }
            b.Add(Row(Btn("修改连接设置",()=>Go("连接设置")),Btn("备份并准备直连",()=>{
                if(Environment.GetCommandLineArgs().Contains("--sandbox")){message="沙箱禁止修改网络";Draw();return;}
                var list=Selected();
                if(!Ask("备份当前网卡设置。请勿通过远程桌面操作。\n"+(client?"本次连接只使用 Windows 身份验证。":"准备共享以下镜像\n"+string.Join("\n",list.Select(p=>p.Name)))))return;
                Work(()=>{plans.Clear();Link.Prepare(cfg,client,list);return "已备份。请接好双机网线，等待物理连接就绪。";});
            },true)));
            return;
        }
        if(link.Client!=client){
            b.Add(L("另一角色正在直连。请先在"+(link.Client?"笔记本":"台式机")+"端恢复。"));
            b.Add(Btn("重新检查",Draw));return;
        }
        b.Add(L(link.Remote+"    ·    本机临时 IP "+link.Local,15,Ink,true));
        b.Add(L("原网络    "+(link.Dhcp?"DHCP":"静态")+"    "+Short(link.Addresses,60),13,Muted));
        b.Add(L("会话    "+link.Id,13,Muted));
        if(link.Phase=="Prepared"){
            b.Add(L("请确认两端已用网线直连，先启动 Server，再启动 Client。"));
            b.Add(Btn(client?"启用直连并登录 SMB":"启用直连并开放本轮共享",()=>{
                if(!Ask($"确认已接好直连线？\n临时地址 {link.Local}/24\n{link.Remote}\n只在受信任的隔离环境操作。"))return;
                Work(()=>{
                    var s=link.Save("Starting");
                    Link.Admin(true);
                    s=s.Save("Active");
                    return Establish(s);
                });
            },true));
        }else if(Native.Marked(link)){
            b.Add(L(client?"优先完成交接，再断开连接。":"共享已启动。等待 Client 结束后再关闭，关闭前请勿接回内网。",14,Teal));
            if(client&&link.Phase is "Connected" or "Active")
                b.Add(Btn("重新连接并读取清单",()=>Work(()=>Establish(link))));
        }else b.Add(L("检测到上次会话中断，先完成恢复和收件核对。",14,"#AB3917"));
        b.Add(Btn(link.Phase=="Prepared"?"取消准备":client?"断开 SMB 并恢复网络":"关闭共享、收取交接包并恢复网络",()=>{
            if(!Ask("确认停止本轮直连？请在恢复成功后再接回原网络。"))return;
            Work(()=>{
                online=false;plans.Clear();
                var note=link.Finish();
                var original=Store.Read();
                cfg=original;lastCatalog=null;excluded.Clear();status.Clear();
                page=client?"双机直连":"待提交列表";
                return note+"已结束本轮。请接回原网络并等待地址就绪。"+(client?"":"复核和推送需分别手动执行。");
            });
        },true));
    }
    string Establish(Link l){
        if(!client)return "已启动直连。请在 Client 上连接。";
        cfg=l.Connect(Store.Read());
        online=true;excluded.Clear();status.Clear();plans.Clear();page="同步中心";
        return "SMB 已连接，已核验 "+cfg.Projects.Length+" 个镜像。选择仓库后获取到本机。";
    }
    string HandOff(Repo p,Plan plan,string id){
        var folder=Path.Combine(cfg.Exchange,id);
        var result=Git.Deliver(cfg,p with{Source=plan.Branch},folder,plan);
        plans.Remove(p.Name);
        if(!online)return result;
        var link=Link.Load()!;
        if(!Native.Marked(link))throw new Exception("直连中断，本机交接包保留在 "+folder);
        Transfer.Send(cfg.Exchange,link.Remote,Transfer.Read(cfg.Exchange).Items.Single(x=>x.Batch==id));
        return "已送达 Server 收件箱，等待手动提交";
    }
    static string Posted(string dir)=>Path.Combine(dir,"posted.txt");
    string Push(Repo p,Plan plan,string id){
        if(client||File.Exists(Link.FilePath)||Active(p)!=id||planBatch.GetValueOrDefault(p.Name)!=id)
            throw new Exception("请恢复原网络并重新复核本轮");
        Git.Upload(cfg,p,plan,id);
        Store.Write(Posted(Path.Combine(cfg.Exchange,id)),plan.Head);
        plans.Remove(p.Name);return status[p.Name]="已上传并回读确认 "+plan.Head[..8];
    }
    string Review(Repo p){
        if(client||File.Exists(Link.FilePath))throw new Exception("恢复网络后才能复核");
        var id=Active(p);
        plans.Remove(p.Name);
        if(!Guid.TryParseExact(id,"N",out _))throw new Exception("无有效批次");
        var dir=Path.Combine(cfg.Exchange,id);
        if(File.ReadAllText(Path.Combine(dir,"ready"))!=p.ServerUrl)throw new Exception("仓库地址已变化");
        var plan=Git.Receive(cfg,p,dir,id);
        if(plan==null)return "未收到交接包";
        if(plan.RemoteId==plan.Head){Store.Write(Posted(dir),plan.Head);return "上游已包含该提交";}
        plans[p.Name]=plan;planBatch[p.Name]=id;
        return "待人工确认";
    }
    void Batch(Repo[] list,Func<Repo,string> task){
        if(list.Length==0){message="请先勾选可处理的仓库";Draw();return;}
        Work(()=>{
            cfg.Validate();
            int ok=0;
            foreach(var p in list){
                try{status[p.Name]=task(p);ok++;}
                catch(Exception e){status[p.Name]="失败 · "+e.Message;}
                try{File.AppendAllText(log,$"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {p.Name}  {status[p.Name]}\n");}catch(IOException){}
            }
            return $"已处理 {list.Length} 个仓库，成功 {ok} 个，失败 {list.Length-ok} 个。请查看逐仓结果。";
        });
    }
    void BatchBar(StackPanel b){
        if(cfg.Projects.Length==0)return;
        var bar=Row(Btn("全选",()=>{excluded.Clear();Draw();}),Btn("清空选择",()=>{foreach(var p in cfg.Projects)excluded.Add(p.Name);Draw();}));
        bar.Add(Btn(client?"批量获取镜像":"批量获取服务器代码",()=>{
            var list=Selected();
            if(!Ask((client?"刷新跟踪分支，空目录将初始化并检出默认分支。":"创建新批次，旧包保留但不再进入当前提交列表。请先处理旧批次。")+"\n"+string.Join("\n",list.Select(x=>x.Name))))return;
            plans.Clear();
            Batch(list,p=>{
                if(!client){Transfer.Export(cfg,p);return "镜像已准备";}
                var id=Transfer.Current(cfg,p);
                if(id=="")throw new Exception("尚无镜像");
                var folder=Path.Combine(cfg.Exchange,id);
                if(File.ReadAllText(Path.Combine(folder,"ready"))!=p.ServerUrl)throw new Exception("地址不符");
                Git.Refresh(p,folder);Store.Write(Path.Combine(folder,"fetched"),id);return "已获取镜像";
            });
        },true));
        if(client){
            bar.Add(Btn("批量预览",()=>Batch(Selected(),p=>{
                plans.Remove(p.Name);
                var id=Transfer.Current(cfg,p);
                var dir=Path.Combine(cfg.Exchange,id);
                if(id==""||!File.Exists(Path.Combine(dir,"fetched")))throw new Exception("请先获取镜像");
                var plan=Git.Preview(cfg,p);
                if(!File.ReadAllLines(Path.Combine(dir,p.Name+".refs")).Contains(plan.BaseId+" refs/heads/server/"+plan.Base))throw new Exception("当前基线不在镜像");
                plans[p.Name]=plan;planBatch[p.Name]=id;
                return plan.Behind>0&&plan.Ahead>0?"失败 · 分支分叉，有冲突风险。请在 IDE 整合后再交接。":plan.Describe;
            })));
            bar.Add(Btn("批量交接",()=>{
                var list=Selected().Where(Eligible).ToArray();
                if(Ask("仅交接以下已预览的可提交项，其他项跳过。\n"+Summary(list)))Batch(list,p=>HandOff(p,plans[p.Name],Active(p)));
            }));
        }else bar.Add(Btn("待提交列表",()=>Go("待提交列表")));
        b.Add(bar);
        if(client&&online)b.Add(Btn("重发本轮未送达的交接包",()=>{
            var list=Selected().Where(p=>File.Exists(Path.Combine(cfg.Exchange,Active(p),"inbox",p.Name+".bundle.ready"))).ToArray();
            if(Ask("重新发送本地已生成的交接包？同内容已送达项不会覆盖。\n"+string.Join("\n",list.Select(p=>p.Name))))Batch(list,p=>{
                var l=Link.Load()!;
                if(!Native.Marked(l))throw new Exception("直连已断开");
                Transfer.Send(cfg.Exchange,l.Remote,Transfer.Read(cfg.Exchange).Items.Single(x=>x.Name==p.Name));return "已送达";
            });
        }));
    }
    bool Eligible(Repo p)=>plans.TryGetValue(p.Name,out var plan)&&!plan.Protected&&plan.Behind==0&&plan.Ahead>0&&Active(p)==planBatch.GetValueOrDefault(p.Name);
    string Summary(Repo[] list)=>string.Join("\n",list.Select(p=>$"{p.Name}  {plans[p.Name].Branch} → {plans[p.Name].Target}  {plans[p.Name].Head}"));
    void Pending(StackPanel b){
        b.Add(L("当前批次收件箱   ·   复核只读上游。提交前请确认已接回内网。",14,Muted));
        var items=cfg.Projects.Where(p=>{
            var id=Transfer.Current(cfg,p);
            return id!=""&&File.Exists(Path.Combine(cfg.Exchange,id,"inbox",p.Name+".bundle.ready"));
        }).ToArray();
        if(items.Length==0){b.Add(L("暂无已送达的交接包"));return;}
        bool PostedAlready(Repo p)=>File.Exists(Posted(Path.Combine(cfg.Exchange,Active(p))));
        b.Add(Row(Btn("刷新",()=>{plans.Clear();Draw();}),Btn("复核选中项",()=>Batch(items.Where(p=>!PostedAlready(p)&&!excluded.Contains(p.Name)).ToArray(),Review)),
            Btn("手动提交到 Git 服务器",()=>{
                var list=items.Where(p=>!PostedAlready(p)&&!excluded.Contains(p.Name)&&Eligible(p)).ToArray();
                if(list.Length==0){message="请先勾选并复核可提交的仓库";Draw();return;}
                if(Ask("即将真实推送以下提交，未复核及冲突项跳过。确认继续？\n"+Summary(list)))
                    Batch(list,p=>Push(p,plans[p.Name],Active(p)));
            },true)));
        foreach(var p in items){
            var done=PostedAlready(p);
            b.Add(Row(Tick(p),L(p.Name,16,Ink,true),L(done?"已提交":Eligible(p)?"等待确认":"已收件 · 待复核",14,Teal)));
            b.Add(L(Short(p.ServerUrl,85),13,Muted));
            if(status.TryGetValue(p.Name,out var s))foreach(var line in s.Chunk(49))b.Add(L(new string(line),13,s.StartsWith("失败")?"#AC351A":Muted));
            if(!done&&Eligible(p)){
                var plan=plans[p.Name];b.Add(L(plan.Branch+" → "+plan.Target+"    新增 "+plan.Ahead+" 个提交",14,Ink,true));
                b.Add(L(plan.Head));b.Add(L(Short(plan.Summary,66)));
            }
        }
    }
}
