using static Bridge.Wire;
using static Bridge.Objects;
namespace Bridge;

public record Transfer(Guid Id,Guid Package,Guid Item,long Epoch,Guid Project,int Revision,
    string Source,string Target,string Base,string Expected,string Tip,string Status="pending",Guid? Replaces=null,string? Reason=null);
public record Review(Guid Id,string Old,string Tip,string Source,string Target,string[] Local,string[] Scope,string Status);
public sealed partial class Exchange
{
    void Allowed(Guid p,string source,string target)
    {
        var rule=rules[p];
        Check(rule.Branches.Contains(source)&&rule.Branches.Contains(target)&&
            rule.Writes?.Contains(new Route(source,target))==true,"项目只读或映射未批准");
        Check(!new[]{"main","master","develop"}.Concat(rule.Protected??[]).Contains(target,StringComparer.OrdinalIgnoreCase),"保护分支");
    }
    static string ReadRef(string repo,string branch)
    {
        Check(Branch(branch));
        var oid=Git(repo,"show-ref","--verify","--hash",Ref(branch));
        Check(Oid(oid),"目标不存在");
        return oid;
    }
    public void Refresh(Guid p,params string[] branches)
    {
        Check(link.Local=="D");
        var s=Ready(); var upstream=Current(s,p).Path;
        foreach(var b in branches){
            Check(rules[p].Branches.Contains(b));
            var tip=ReadRef(upstream,b);
            Fetch(Cache(p),upstream,tip);
            Tree(Cache(p),tip);
            Git(Cache(p),"update-ref",Ref(b),tip);
        }
        s.Sequence++;Save(s);
    }
    public Handoff PreviewDelivery(Guid p,string target)
    {
        var plan=Preview(p);
        Allowed(p,plan.Branch,target);
        Check(plan.Ahead>0&&plan.Behind==0,"无本地新增或源已分叉");
        var repo=Cache(p);
        var old=Ready().Tips[K(p,target)];
        Check(Contains(repo,plan.Before,old)&&old!=plan.Before,"目标不能快进");
        return new(p,plan.Branch,target,plan.After,old,plan.Before,plan.Index,
            Range(repo,plan.After,plan.Before),Range(repo,old,plan.Before));
    }
    public Draft Deliver(Handoff h,bool confirm,bool cross=false)
    {
        Check(confirm&&(h.Source==h.Target||cross),"跨分支需单独确认");
        var now=PreviewDelivery(h.Project,h.Target);
        Check(now.Local.SequenceEqual(h.Local)&&now.Scope.SequenceEqual(h.Scope)&&
            now with{Local=h.Local,Scope=h.Scope}==h,"交接预览已改变");
        Git(Cache(h.Project),"update-ref",Ref(h.Source),h.Tip);
        return Build(new(){{h.Project,[h.Source]}},h)!;
    }
    static void Retire(Ledger s,long epoch)
    {
        foreach(var t in s.Tasks.Values.ToArray())
            if(t.Epoch<epoch && t.Status=="pending") s.Tasks[t.Id]=t with{Status="retired",Reason="设备代次已更新"};
    }
    void Register(Ledger s,Manifest m,Item item,Head h)
    {
        var p=item.Project;
        Allowed(p,h.Branch,h.Target!);
        Check(s.Offered.Contains(K(p,h.Branch)+"/"+h.Base)&&s.Offered.Contains(K(p,h.Target!)+"/"+h.Expected),"未提供过的基线");
        var t=new Transfer(Guid.NewGuid(),m.Package,item.Id,m.Generation,p,item.Revision,h.Branch,h.Target!,h.Base!,h.Expected!,h.Tip);
        if(s.Tasks.Values.Any(a=>a.Project==p&&a.Target==t.Target&&a.Tip==t.Tip&&a.Expected==t.Expected&&
            a.Status is "pending" or "unknown")) return;
        s.Tasks.Add(t.Id,t);
    }
    static void Result(Ledger s,Transfer t,string status)
    {
        s.Tasks[t.Id]=t with{Status=status};Note(s,t.Project,t.Target,t.Tip,status);
        s.Offered.Add(K(t.Project,t.Target)+"/"+t.Tip);
        if(t.Epoch==s.Remote)
            s.Queue.Add(new(status,t.Project,t.Source,[t.Tip],t.Package,t.Item,Epoch:t.Epoch,Version:2));
    }
    string VerifyTask(Ledger s,Transfer t)
    {
        Check(link.Local=="D"&&t.Revision==rules[t.Project].Revision,"规则已改变");
        Allowed(t.Project,t.Source,t.Target);
        var repo=Cache(t.Project);
        Check(Git(repo,"rev-parse","refs/keep/"+t.Tip)==t.Tip && t.Base!=t.Tip&&Contains(repo,t.Tip,t.Base),"源提交不可用");
        return Current(s,t.Project).Path;
    }
    public Review InspectTask(Guid id)
    {
        var s=Ready();var t=s.Tasks[id];
        Check(t.Status=="pending"&&t.Epoch==s.Remote,"任务已关闭或结果未知");
        var upstream=VerifyTask(s,t);
        var repo=Cache(t.Project);
        var old=ReadRef(upstream,t.Target);
        Fetch(repo,upstream,old);
        var local=Range(repo,t.Base,t.Tip);
        var scope=Range(repo,old,t.Tip);
        if(scope.Length==0){
            Result(s,t,"included");Save(s);
            return new(id,old,t.Tip,t.Source,t.Target,local,scope,"included");
        }
        Check(old==t.Expected && Contains(repo,t.Tip,old),"目标变化或分叉，请重新获取");
        return new(id,old,t.Tip,t.Source,t.Target,local,scope,"ready");
    }
    public void Cancel(Guid id,string reason,Guid? replacement=null)
    {
        var s=Ready();var t=s.Tasks[id];
        Check(t.Status=="pending"&&!string.IsNullOrWhiteSpace(reason));
        if(replacement!=null){
            var next=s.Tasks[replacement.Value];
            Check(next.Id!=id&&next.Project==t.Project&&next.Target==t.Target&&next.Status=="pending");
            Check(InspectTask(next.Id).Status=="ready");
            s.Tasks[next.Id]=next with{Replaces=id};
        }
        s.Tasks[id]=t with{Status=replacement==null?"cancelled":"replaced",Reason=reason};
        Save(s);
    }
    public string Push(Review approved,bool confirm,bool cross=false)
    {
        Check(confirm && (approved.Source==approved.Target||cross),"跨分支需单独确认");
        var now=InspectTask(approved.Id);
        if(now.Status=="included") return "included";
        Check(now.Local.SequenceEqual(approved.Local)&&now.Scope.SequenceEqual(approved.Scope)&&
            now with{Local=approved.Local,Scope=approved.Scope}==approved,"复核范围已变化");
        var s=Ready();var t=s.Tasks[now.Id];
        Check(!s.Tasks.Values.Any(a=>a.Project==t.Project&&a.Target==t.Target&&a.Status=="unknown"),"先核实未知结果");
        var upstream=VerifyTask(s,t);
        // Local simulation only. Import objects without touching heads, then compare-and-swap.
        Fetch(upstream,Cache(t.Project),t.Tip);
        Check(Contains(upstream,t.Tip,now.Old));
        s.Tasks[t.Id]=t with{Status="unknown"};Save(s);
        fault?.Invoke("before-write");
        Git(upstream,"update-ref","--no-deref",Ref(t.Target),t.Tip,now.Old);
        fault?.Invoke("lost-response");
        return Resolve(t.Id,true);
    }
    public string Resolve(Guid id)=>Resolve(id,false);
    string Resolve(Guid id,bool acknowledged)
    {
        var s=Ready();var t=s.Tasks[id];
        Check(t.Status=="unknown");
        var upstream=Current(s,t.Project).Path;
        var actual=ReadRef(upstream,t.Target);
        Fetch(Cache(t.Project),upstream,actual);
        if(Contains(Cache(t.Project),actual,t.Tip)){
            Result(s,t,acknowledged&&actual==t.Tip?"pushed":"included");
        }else if(actual==t.Expected && t.Epoch==s.Remote)
            s.Tasks[id]=t with{Status="pending",Reason="已核实未更新，需重新复核"};
        else s.Tasks[id]=t with{Status="changed",Reason="目标或代次变化，未核实写入"};
        Save(s);
        return s.Tasks[id].Status;
    }
}
