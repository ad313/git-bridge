using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using Bridge;
using System.Diagnostics;
using static Bridge.Wire;
namespace BridgeDesktop;
sealed partial class Views
{
    static string Status(string v)=>v switch{
        "received"=>"已入库","unknown"=>"结果未知","pending"=>"待复核","included"=>"已包含","pushed"=>"已推送",
        "retired"=>"代次失效","changed"=>"目标变化","cancelled"=>"已取消","replaced"=>"已替代","missing"=>"缺前置",
        "draft"=>"本机试算","import"=>"已接收","export"=>"已导出","sent"=>"已确认转交","repair"=>"已转交补包",
        "resent"=>"已重发","duplicate"=>"重复收件","control"=>"已处理消息","checkout"=>"首次检出","advance"=>"工作区快进",
        "more"=>"版本声明（可继续）","next"=>"请求下一页","have"=>"已有版本","late"=>"迟到，未应用",_=>v};
    internal void Open(string path){
        Run(()=>{var hash=Digest(path);return (m:X.InspectFile(path),hash);},preview=>{
            var m=preview.m;
            View("打开离线包",[T($"{Path.GetFileName(path)}    {Size(new FileInfo(path).Length)}    ·    来自{(m.From=="D"?"台式机":"笔记本")}"),
                T("已核对签名与摘要。确认后只接收对象和消息，不更新工作区或写入上游。"),
                ..m.Items.Select(i=>Card(Accent(session.Name(i.Project)),T(Heads(i)),T("前置  "+(i.Requires.Length==0?"无":string.Join("  ",i.Requires.Select(Short)))))),
                ..m.Messages.Select(MessageLine),
                B("确认接收",()=>Run(()=>{return X.Accept(path,preview.hash);},r=>{
                    if(r.Contains("missing"))View("需要补包",[T("已保留独立成功的项目。将缺口消息传回另一端，请对方重新试算对应项目。"),
                        ..m.Items.Select(i=>T(session.Name(i.Project)+"    所需前置  "+string.Join(" ",i.Requires))),B("生成补包请求",()=>Prepare([]),true)]);
                    else Done(string.Join("  ·  ",r.Split(',').Select(Status)));
                }),true)]);
        });
    }
    Label MessageLine(Message a)=>T($"{session.Name(a.Project)}    {a.Branch}    {Status(a.Kind)}    {string.Join(" ",a.Oids.Select(Short))}");
    static string Heads(Item i)=>string.Join("\n",i.Heads.Select(h=>$"{h.Branch} → {h.Target??h.Branch}    {Short(h.Tip)}"));
    internal void Export(){
        if(!session.Desktop){
            View("笔记本导出",[T("交接仅包含已提交内容。需要补包或只读同步时，可以单独导出消息。"),B("仅导出消息",()=>Prepare([])),
                ..session.Config.Projects.Where(p=>X.ReadState().Bindings.ContainsKey(p.Id)).Select(p=>B(p.Name+"    检查工作区并交接",()=>Run(()=>X.Preview(p.Id),UpdatePage)))]);
            return;
        }
        var checks=session.Config.Projects.SelectMany(p=>p.Rule.Branches.Select(b=>(p.Id,b,box:Tick(p.Name+"    /    "+b)))).ToArray();
        View("选择下发范围",[T("勾选本轮需要的分支。同仓库共享对象只打包一次，未发回执会一起带上。"),
            ..checks.Select(x=>x.box),B("试算离线包",()=>Prepare(checks.Where(t=>t.box.IsChecked==true).GroupBy(t=>t.Id).ToDictionary(g=>g.Key,g=>g.Select(x=>x.b).ToArray())),true)]);
    }
    void Prepare(Dictionary<Guid,string[]> selected)=>Run(()=>X.Prepare(selected),DraftPage);
    internal void DraftPage(Draft? draft){
        if(draft==null){Done("没有待发内容，本轮 0 B");return;}
        Run(()=>{var m=X.InspectDraft(draft);return (m,changes:X.ListChanges(m));},v=>ShowDraft(draft,v.m,v.changes));
    }
    internal void ShowDraft(Draft d,Manifest m,Changes[] changes){
        var full=Tick("确认本轮完整历史传输");
        var extra=Tick("允许本包超出上述预算");
        var budget=Input(session.Config.Budget.ToString(),170);
        var unique=changes.SumByProject();
        View("导出试算",[Card(Accent($"{Size(d.Size)}    ·    {d.Size:N0} 字节",22),T($"{m.Items.Length} 个项目    ·    {unique} 条唯一提交（全量仅列顶端）    ·    {m.Messages.Length} 条消息"),
            T($"代码载荷 {m.Items.Sum(i=>i.Size):N0} B    ·    清单与封装 {d.Size-m.Items.Sum(i=>i.Size):N0} B")),
            ..m.Items.OrderByDescending(i=>i.Size).Select(i=>Card(Accent(session.Name(i.Project)+"     "+Size(i.Size)),T(Heads(i)),
                T(i.Requires.Length==0?"全量 · 未取得可用共同基础，建议先交换版本声明":"增量 · 前置 "+string.Join("  ",i.Requires.Select(Short))),
                T(string.Join("    ",changes.Where(c=>c.Project==i.Project).Select(c=>c.Branch+"  "+c.Ids.Length+" 条"))))),
            ..m.Messages.Select(MessageLine),Row(T("本机预算（字节）"),budget),
            d.Full?full:T("本包无需全量确认"),extra,Row(B("调整范围",Export),B("确认生成文件",()=>{
                Check(long.TryParse(budget.Text,out var bytes)&&bytes>0,"预算请输入正整数");
                Check(!d.Full||full.IsChecked==true,"请单独确认全量传输");
                Check(d.Size<=bytes||extra.IsChecked==true,"超出预算，请调整范围或单独确认");
                session.Save(session.Config with{Budget=bytes});
                var ok=full.IsChecked==true;var over=extra.IsChecked==true;
                Run(()=>X.Publish(d,bytes,ok,over),path=>Published(d.Id,path));
            },true))]);
    }
    void Published(Guid id,string path){
        var repair=Tick("本次补发缺失对象");
        View("已生成离线文件",Card(Accent(Size(new FileInfo(path).Length)),T(path)),T("请手动转交。只有确认实际转交后，才会计入发送量。"),repair,
            Row(B("另存副本",()=>{if(Folder("选择转交目录") is string f)Act(()=>File.Copy(X.Resend(id),Path.Combine(f,Path.GetFileName(path))),"已另存，确认转交后可从已导出文件登记");}),
                B("确认已转交一次",()=>{X.ConfirmTransfer(id,repair.IsChecked==true);Done("本次转交已登记");},true)));
    }
    internal void Outbox(){
        var s=X.ReadState();
        View("已导出文件",[T("重发请选择原文件。每次确认都会累计一份实际转交量。"),
            ..s.Events.Where(e=>e.Kind=="export").Reverse().Select(e=>{
                var m=e.Pack!;
                int n=s.Events.Count(a=>a.Pack?.Package==m.Package&&a.Kind is "sent" or "repair" or "resent");
                int ack=m.Items.SelectMany(i=>i.Heads.Select(h=>(i.Id,h.Branch))).Count(x=>s.Results.Values.Any(a=>a.Item==x.Id&&a.Branch==x.Branch&&a.Kind!="missing"));
                return Card(Accent($"{e.Time:g}    {Size(e.Bytes)}    {Short(m.Package.ToString())}"),T($"确认转交 {n} 次   ·   "+(m.Items.Length==0?"消息包":ack==0?"对端未确认":$"已确认 {ack} 个分支")),B("取回或登记转交",()=>Published(m.Package,X.Resend(m.Package))));
            })]);
    }
    internal void Storage()=>Run(()=>X.Inventory(),ShowStorage);
    internal void ShowStorage(Usage u){
        var rows=X.ReadState().Events;
        long Sum(params string[] kinds)=>rows.Where(e=>kinds.Contains(e.Kind)).Sum(e=>e.Bytes);
        View("流量与存储",[Card(Accent($"已确认发送   {Sum("sent","resent","repair"):N0} B       已接收   {Sum("import","missing","duplicate"):N0} B",18),
            T($"其中重发 {Sum("resent"):N0} B   ·   补包 {Sum("repair"):N0} B   ·   重复收件 {Sum("duplicate"):N0} B"),
            T($"试算 {Sum("draft"):N0} B   ·   生成 {Sum("export"):N0} B   （均不计入发送）"),
            T("按本机文件长度统计，未计渠道开销。接收量含重复导入。")),
            T($"当前角色占用 {Size(u.Total)}    可清理 {Size(u.Drafts.Sum(f=>f.Bytes))}",17),
            T("仅清理已失效的试算文件。保留最新预览、仓库、未决任务、所有收发副本、回执和转交目录。"),
            ..u.Drafts.Select(f=>T($"{f.Bytes:N0} B   {f.File}")),
            u.Drafts.Length==0?T("暂无可清理文件"):B("确认清理上述试算文件",()=>Act(()=>X.CleanDrafts(u),"已清理失效试算"))]);
    }
    internal void Detail(Guid p,string id)=>Run(()=>X.CommitText(p,id,true),s=>View("提交详情",T(session.Name(p)),T(s)));
    internal void History(bool errors=false,string query="",int offset=0){
        var input=Input(query);
        var filter=Tick("仅异常",errors);
        void Search()=>History(filter.IsChecked==true,input.Text.Trim());
        var entries=X.ReadState().Events.AsEnumerable().Reverse().Where(e=>!errors||e.Kind is "missing" or "duplicate"||e.Pack?.Messages.Any(m=>m.Kind=="missing")==true).ToArray();
        Run(()=>Find(entries,query),matches=>{
            var list=new List<Element>{Row(input,B("搜索",Search,true),filter),
                T($"按日期、项目、分支、方向、状态、作者、提交 ID 或注释搜索    ·    {matches.Count} 条")};
            foreach(var (entry,text,commits) in matches.Skip(offset).Take(12)){
                list.Add(Card([Accent($"{entry.Time:g}    {Status(entry.Kind)}    {Size(entry.Bytes)}"),T(text),
                    ..commits.Select(c=>B(session.Name(c.Item1)+"   "+Short(c.Item2),()=>Detail(c.Item1,c.Item2)))]));
            }
            if(offset>0) list.Add(B("上一页",()=>History(errors,query,offset-12)));
            if(matches.Count>offset+12) list.Add(B("下一页",()=>History(errors,query,offset+12)));
            View("同步历史",list.ToArray());
        });
    }
    internal List<(Entry,string,(Guid,string)[])> Find(Entry[] entries,string query){
        var matches=new List<(Entry,string,(Guid,string)[])>();
        var meta=new Dictionary<(Guid,string),string>();
        var previous=new Dictionary<Guid,(Guid,string)[]>();
        foreach(var e in entries){
            var m=e.Pack;
            string text=m==null?$"{session.Name(e.Project)}    {e.Branch}    {e.Tip}":
                (m.From=="D"?"台式机 → 笔记本":"笔记本 → 台式机")+"   "+m.Package+"\n"+
                string.Join("\n",m.Items.Select(i=>session.Name(i.Project)+"    "+Heads(i)).Concat(m.Messages.Select(a=>session.Name(a.Project)+" "+a.Branch+" "+Status(a.Kind))));
            (Guid,string)[] commits=m==null?[(e.Project,e.Tip)]:[];
            if(m!=null)try{
                if(!previous.TryGetValue(m.Package,out var ids))
                    previous[m.Package]=ids=X.ListChanges(m).SelectMany(c=>c.Ids.Select(id=>(c.Project,id))).Distinct().ToArray();
                commits=ids;
            }
                catch(InvalidDataException){text+=" · 对象不齐，暂无法展开";}
            if(query.Length>0&&!($"{e.Time:yyyy-MM-dd} {Status(e.Kind)} {text}".Contains(query,StringComparison.OrdinalIgnoreCase))){
                bool Has((Guid,string) c){
                    if(!meta.TryGetValue(c,out var value)){
                        try{value=X.CommitText(c.Item1,c.Item2);}catch(InvalidDataException){value=c.Item2;}
                        meta[c]=value;
                    }
                    return value.Contains(query,StringComparison.OrdinalIgnoreCase);
                }
                commits=commits.Where(Has).ToArray();if(commits.Length==0)continue;
            }
            matches.Add((e,text,commits));
        }
        return matches;
    }
}
static class Totals
{
    public static int SumByProject(this Changes[] rows)=>rows.SelectMany(c=>c.Ids.Select(id=>(c.Project,id))).Distinct().Count();
}
