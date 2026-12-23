using System.Collections.Immutable;
using System.Text;
using System.Text.RegularExpressions;

namespace GitBridge;

public partial class Delivery
{
    static readonly SemaphoreSlim Writer = new(1,1);
    static string Pending(Ticket t) => "refs/pending/"+t.Id.ToString("N");
    static string Reason(Exception e) => e is InvalidDataException ? e.Message : "无法核实上游或本机对象";
    static async Task<string?> Observe(Ticket t)
    {
        var h = new History(t.Repo);
        var target = Head(t.Data.TargetBranch);
        var lines = await h.Read("ls-remote","--refs","--",t.Source,target);
        if (lines.Length==0) return null;
        var fields = lines.Split('\t');
        Require(fields.Length==2 && fields[1]==target,"目标引用不唯一。");
        await h.Read("fetch","--no-tags","--no-recurse-submodules","--",t.Source,target);
        var actual = await h.Read("rev-parse","FETCH_HEAD^{commit}");
        Require(fields[0]==actual,"上游正在变化，请重新复核。");
        return actual;
    }
    static async Task<bool> Includes(Ticket t,string? oid)
    {
        if (oid==null) return false;
        if (oid==t.Data.TipOid) return true;
        return (await new History(t.Repo).Compare(t.Data.TargetBranch,t.Data.TipOid,oid)).Removed.Length==0;
    }

    async Task<Review> Inspect(Ticket t)
    {
        try
        {
            Current(t);
            Require(t.Identity.Length!=0,"当前上游无法核实推送条件，仅开放本机裸仓库。");
            Require(await Workspace.Git(t.Source,"rev-parse","--is-bare-repository")=="true","需要本机裸仓库。");
            var h = new History(t.Repo);
            var m = t.Data;
            Require(await h.Read("rev-parse",Pending(t))==m.TipOid,"待推提交已变化。");
            var delta = await h.Compare(m.TargetBranch,m.BaseOid,m.TipOid);
            Require(delta.Removed.Length==0 && delta.Added.Length>0 && delta.Added.SequenceEqual(t.Oids),"复核范围已改变。");
            var u = await Observe(t);
            if (await Includes(t,u))
            {
                var status = t.Locked ? "已包含，推送来源未确认" : "公司已包含";
                Save(t with { State=t.Locked ? DeliveryState.Unattributed : DeliveryState.Included },status,remote:u);
                return new(t,status,u,false);
            }
            if (t.Locked) return new(t,"结果待确认，禁止重发",u,false);
            if (u!=m.BaseOid) return new(t,u==null ? "目标不存在，禁止新建" : "目标已变化，请重新整合",u,false);
            if (Book.Tasks.Any(o=>o.Id!=t.Id && o.Open && o.Key==t.Key))
                return new(t,"同一目标存在多个任务，请核对替代关系",u,false);
            return new(t,"可推送",u,true);
        }
        catch (Exception e) { return new(t,t.Locked ? "结果待确认，禁止重发" : Reason(e),null,false); }
    }
    public async Task<Review[]> ReviewAll()
    {
        var results = new List<Review>();
        foreach (var t in Book.Tasks.Where(t=>t.Open)) results.Add(await Inspect(t));
        return results.ToArray();
    }

    static string Guard(Ticket t)
    {
        var m = t.Data;
        Require(m.BaseOid.Any(c=>c!='0') && Regex.IsMatch(m.BaseOid,@"\A[a-f0-9]+\z") &&
            Regex.IsMatch(m.TargetBranch,@"\A[\p{L}\p{N}._/-]+\z"),"无效目标或旧值。");
        var expected = $"{Pending(t)} {m.TipOid} {Head(m.TargetBranch)} {m.BaseOid}";
        var directory = Path.Combine(t.Repo,"guards",Guid.NewGuid().ToString("N"));
        ProjectFiles.Local(Directory.CreateDirectory(directory).FullName);
        // Git may omit up-to-date refs. An empty proposal is safe but never counts as a write.
        var script = "#!/bin/sh\nIFS= read -r line || exit 0\n"+
            "reject() { echo blocked > \"$(dirname \"$0\")/blocked\"; exit 1; }\n"+
            $"[ \"$line\" = '{expected}' ] || reject\n"+
            "if IFS= read -r extra; then reject; fi\nexit 0\n";
        Write(Path.Combine(directory,"pre-push"),Encoding.UTF8.GetBytes(script));
        return directory.Replace('\\','/');
    }

    // Fault injection is restricted to the isolated test assembly.
    internal Func<Ticket,string,Task>? Checkpoint { get; init; }

    public async Task<string[]> Push(Review[] choices,Func<bool>? stop=null)
    {
        Require(choices.Length>0 && choices.All(r=>r.Allowed && r.Observed==r.Item.Data.BaseOid) &&
            choices.Select(r=>r.Item.Key).Distinct().Count()==choices.Length,"请选择可推送的独立目标。");
        var frozen = new ReviewPlan(Guid.NewGuid(),DateTimeOffset.UtcNow,choices.Select(r =>
        {
            var t=r.Item;
            return new ReviewGroup(t.Id,t.Data.RepoId,t.Source,t.Data.SourceBranch,t.Data.TargetBranch,t.Data.Revision,
                t.Data.BaseOid,r.Observed!,t.Data.TipOid,[..t.Oids]);
        }).ToImmutableArray());
        await Writer.WaitAsync();
        try
        {
            Store.Save(Path.Combine(store.Home(Role.Server),"operations",frozen.Id.ToString("N")+".json"),frozen);
            var results = new List<string>();
            foreach (var group in frozen.Groups)
            {
                if(stop?.Invoke()==true) { results.Add("已停止后续推送，请重新复核。"); break; }
                Storage.RequireSpace(store.Home(Role.Server),0);
                var t = Book.Tasks.Single(x=>x.Id==group.Operation);
                var label = t.Name+" → "+group.Target+"   ";
                if (!t.Open || t.Locked || t.Data.RepoId!=group.RepoId || t.Source!=group.UpstreamId ||
                    t.Data.SourceBranch!=group.Source || t.Data.TargetBranch!=group.Target || t.Data.Revision!=group.RuleVersion ||
                    t.Data.TipOid!=group.PendingHead || t.Data.BaseOid!=group.UpstreamHead || !t.Oids.SequenceEqual(group.OrderedOids))
                { results.Add(label+"确认已失效"); continue; }
                var review = await Inspect(t);
                if (!review.Allowed) { results.Add(label+review.Message); continue; }
                var attempt = Guid.NewGuid();
                var sending = false;
                try
                {
                    var hooks = Guard(t);
                    var target = Head(group.Target);
                    var src = Pending(t);
                    if (Checkpoint!=null) await Checkpoint(t,"before");
                    Current(t);
                    Require(Book.Tasks.Single(o=>o.Id==t.Id).State==t.State &&
                        await new History(t.Repo).Read("rev-parse",src)==group.PendingHead,"任务或引用已变化。");
                    Save(t with {State=DeliveryState.Sending},"已确认，发送中",attempt,group.UpstreamHead);
                    sending = true;
                    var runner = new GitRunner(true) { CaptureStatus=true };
                    var response = await runner.Run(t.Repo,default,"-c","core.hooksPath="+hooks,
                        "-c","push.followTags=false","push","--porcelain","--no-follow-tags","--recurse-submodules=no",
                        "--",t.Source,src+":"+target);
                    if (Checkpoint!=null) await Checkpoint(t,"after");
                    if (runner.ExitCode != 0 && File.Exists(Path.Combine(hooks,"blocked")))
                    {
                        Save(t with {State=DeliveryState.Rejected},"目标变化，连接已中止",attempt);
                        results.Add(label+"目标变化，连接已中止");
                        continue;
                    }
                    var rows = response.Split('\n').Where(s=>s.Length>=2 && s[1]=='\t').ToArray();
                    var unexpected = rows.Length>1 || rows.Any(r=>r.Split('\t')[1]!=src+":"+target || !" =!".Contains(r[0]));
                    if (unexpected)
                    {
                        Save(t with {State=DeliveryState.Unknown},"异常引用回执，暂停后续推送",attempt);
                        results.Add(label+"异常回执，后续推送已停止");
                        break;
                    }
                    var flag = rows.Length==1 ? rows[0][0] : '?';
                    var v = await Observe(t);
                    var contains = await Includes(t,v);
                    var (state,message) = (flag,runner.ExitCode,contains) switch
                    {
                        (' ',0,true) => (DeliveryState.Verified,$"已推送并复核 {group.OrderedOids.Length} 个提交"),
                        ('=',0,true) => (DeliveryState.Unchanged,"无需更新"),
                        (_,_,true) => (DeliveryState.Unattributed,"已包含，推送来源未确认"),
                        ('!',_,false) => (DeliveryState.Rejected,"推送被拒绝，请重新复核"),
                        _ => (DeliveryState.Unknown,"结果待确认，禁止重发")
                    };
                    Save(t with {State=state},message,attempt,v,state==DeliveryState.Verified ? group.OrderedOids.Length : 0);
                    results.Add(label+message);
                    if(state==DeliveryState.Unknown) break;
                }
                catch (Exception e)
                {
                    var status = sending ? "结果待确认，禁止重发" : Reason(e);
                    if (sending) Save(t with {State=DeliveryState.Unknown},status,attempt);
                    results.Add(label+status);
                    if(sending || Storage.Stop(e)) break;
                }
            }
            return results.ToArray();
        }
        finally { Writer.Release(); }
    }
}

