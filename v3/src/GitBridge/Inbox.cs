using System.Text.Json;
using System.Text.RegularExpressions;

namespace GitBridge;

public enum DeliveryState { Pending, Sending, Unknown, Verified, Included, Unchanged, Unattributed, Rejected, Replaced, Cancelled }
public record Ticket(Manifest Data, string Name, string Source, string Identity, string Repo, CommitInfo[] Commits,
    string[] Existing, DeliveryState State = DeliveryState.Pending, Guid? Related = null)
{
    public Guid Id => Data.TransferId;
    public string Key => (Identity == "" ? Source : Identity) + "#" + Data.TargetBranch;
    public bool Open => State is DeliveryState.Pending or DeliveryState.Sending or DeliveryState.Unknown or DeliveryState.Rejected;
    public bool Locked => State is DeliveryState.Sending or DeliveryState.Unknown;
    public string[] Oids => Commits.Select(c=>c.Oid).ToArray();
}
public record DeliveryEvent(Guid Id, Guid Operation, DateTimeOffset Time, string Status, string? Remote, int Count);
public record Ledger(Ticket[] Tasks, DeliveryEvent[] Events);
public record Review(Ticket Item, string Message, string? Observed, bool Allowed);
public record Conflict(Ticket Old, Ticket New, string[] OnlyOld, string[] OnlyNew);

public partial class Delivery
{
    string FileName => Path.Combine(store.Home(Role.Server),"deliveries.json");
    public Ledger Book => ProjectFiles.Read(FileName,new Ledger([],[]));
    void Save(Ticket task, string status, Guid op = default, string? remote = null, int count = 0, Ticket? replacement = null)
    {
        var book = Book;
        var entries = book.Tasks.Select(t=>t.Id==task.Id ? task : t.Id==replacement?.Id ? replacement : t);
        if (!book.Tasks.Any(t=>t.Id==task.Id)) entries=entries.Append(task);
        var e = new DeliveryEvent(task.Id,op,DateTimeOffset.UtcNow,status,remote,count);
        Store.Save(FileName,new Ledger(entries.ToArray(),[..book.Events,e]));
    }
    static void Rules(Project project, Manifest m)
    {
        ProjectFiles.Check(project.Name,project.DefaultBranch,project.Branches.Select(b=>new PreviewBranch(b.Name,b.Target)).ToArray());
        Require(project.Enabled && project.Id==m.RepoId && project.Revision==m.Revision &&
            project.Branches.Any(b=>b.Name==m.SourceBranch && b.Target==m.TargetBranch) &&
            project.Branches.Any(b=>b.Name==m.TargetBranch && !b.Protected),"项目已停用、规则变化或目标受保护。");
    }
    void Current(Ticket t)
    {
        var p = new ServerProjects(store).All.SingleOrDefault(p=>p.Id==t.Data.RepoId)
            ?? throw new InvalidDataException("项目已移除。");
        Rules(p,t.Data);
        Require(p.Source==t.Source && Identity(p.Source)==t.Identity,"上游身份已变化。");
    }

    public async Task<string[]> Receive()
    {
        var messages = new List<string>();
        var root = Path.Combine(store.Home(Role.Server),"sessions");
        if (!Directory.Exists(root)) return [];
        foreach (var path in Directory.EnumerateDirectories(root).Order())
        {
            if (!Guid.TryParseExact(Path.GetFileName(path),"N",out var session)) continue;
            ProjectFiles.Local(path);
            var sealedDir = Path.Combine(path,"sealed");
            var live = Inbox(store,session);
            if (Directory.Exists(live))
            {
                ProjectFiles.Local(live);
                Directory.Move(live,sealedDir);
            }
            if (!Directory.Exists(sealedDir)) continue;
            ProjectFiles.Local(sealedDir);
            var approval = JsonSerializer.Deserialize<Approval>(File.ReadAllBytes(Path.Combine(path,"approval.json")))!;
            Require(approval.Batch.Session==session,"会话记录不匹配。");
            foreach (var dir in Directory.EnumerateFileSystemEntries(sealedDir))
            {
                try
                {
                    ProjectFiles.Local(dir);
                    if (!Directory.EnumerateFileSystemEntries(dir).Any()) continue;
                    var project = approval.Projects.SingleOrDefault(p=>p.Id.ToString("N")==Path.GetFileName(dir))
                        ?? throw new InvalidDataException("项目未授权。");
                    var files = Directory.EnumerateFileSystemEntries(dir).ToArray();
                    Require(files.Length==1,"同一项目存在多份交接。");
                    var result = await Accept(approval,project,ProjectFiles.Local(files[0]));
                    if (result != null) messages.Add(project.Name+" · "+result);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException && !Storage.Stop(ex))
                {
                    var reason = ex is InvalidDataException ? ex.Message : "收件不完整或 Git 校验失败";
                    messages.Add("已隔离 · "+reason);
                    Store.Save(Path.Combine(path,"quarantine-"+Digest(System.Text.Encoding.UTF8.GetBytes(dir))+".json"),new { reason });
                }
            }
        }
        return messages.ToArray();
    }

    async Task<string?> Accept(Approval approval, Project p, string folder)
    {
        Require(Directory.EnumerateFileSystemEntries(folder).Count()==3,"收件文件数量不符。");
        var data = File.ReadAllBytes(Regular(folder,"manifest.json",65536));
        Require(File.ReadAllText(Regular(folder,"READY",128))==Digest(data),"交接标记校验失败。");
        var m = JsonSerializer.Deserialize<Manifest>(data,Format) ?? throw new InvalidDataException("清单为空。");
        Require(m.Version==3 && m.TransferId!=Guid.Empty && m.TransferId.ToString("N")==Path.GetFileName(folder)
            && m.SessionId==approval.Batch.Session && m.RepoId==p.Id && m.Bytes>0 &&
            Regex.IsMatch(m.TipOid,@"\A(?:[a-f0-9]{40}|[a-f0-9]{64})\z"),"交接身份无效。");
        Rules(p,m);
        var frozen = approval.Batch.Items.Single(i=>i.Id==m.RepoId);
        Require(frozen.Revision==m.Revision && frozen.Tips[m.SourceBranch]==m.SourceOid &&
            frozen.Tips[m.TargetBranch]==m.BaseOid,"冻结基线已变化。");
        var file = Regular(folder,"changes.bundle",m.Bytes);
        using var guard = File.OpenRead(file);
        Require(guard.Length==m.Bytes && await Hash(file)==m.Sha256,"增量包摘要不符。");
        var prior = Book.Tasks.SingleOrDefault(t=>t.Id==m.TransferId);
        if (prior != null)
        {
            Require(prior.Data==m,"同号内容冲突。");
            return null;
        }
        Storage.RequireSpace(path:store.Home(Role.Server),estimate:checked(m.Bytes*2));
        var repo = Path.Combine(store.Home(Role.Server),"pending",Guid.NewGuid().ToString("N"));
        ProjectFiles.Local(Directory.CreateDirectory(repo).FullName);
        var history = new History(repo);
        var draft = new Ticket(m,p.Name,p.Source,approval.Identities[p.Id],repo,[],[]);
        Current(draft);
        await history.Read("init","--bare","--template=");
        var cache = ProjectFiles.Local(Path.Combine(store.Home(Role.Server),"history",p.Id.ToString("N")));
        await history.Read("fetch","--no-tags","--no-recurse-submodules",cache,$"refs/snapshots/{m.BaseOid}:refs/base/target");
        Require(await history.Read("rev-parse","refs/base/target")==m.BaseOid,"可信基线缺失。");
        await history.Read("bundle","verify",file);
        Require(await history.Read("bundle","list-heads",file)==m.TipOid+" "+Head(m.SourceBranch),"交接包声明了额外或错误的引用。");
        await history.Read("-c","fetch.fsckObjects=true","fetch","--no-tags","--no-recurse-submodules",file,
            Head(m.SourceBranch)+":refs/check/tip");
        Require(await history.Read("rev-parse","refs/check/tip^{commit}")==m.TipOid,"交接头不符。");
        await history.Read("fsck","--full","--no-dangling");
        var objects = (await history.Read("cat-file","--batch-all-objects","--batch-check=%(objectname)")).Split('\n');
        var reachable = (await history.Read("rev-list","--objects","--no-object-names",m.TipOid)).Split('\n');
        Require(objects.ToHashSet().SetEquals(reachable),"包含目标不可达对象。");
        var source = await history.Compare(m.SourceBranch,m.SourceOid,m.TipOid);
        var target = await history.Compare(m.TargetBranch,m.BaseOid,m.TipOid);
        Require(source.Added.Length>0 && target.Added.Length>0 && source.Removed.Length==0 &&
            target.Removed.Length==0,"不是严格快进，或没有本地新增。");
        var modes = await history.Read("diff","--raw","--no-abbrev",m.BaseOid,m.TipOid);
        Require(!Regex.IsMatch(modes,@"(?m)^:\d+ (120000|160000) ") && !modes.Contains(".gitmodules"),
            "暂不支持链接或子模块。");
        var commits = new List<CommitInfo>();
        foreach (var page in target.Added.Chunk(50))
            commits.AddRange((await history.Commits(p.Id,page)).Select(r=>r.Info));
        var ticket = draft with { Commits=commits.ToArray(), Existing=target.Added.Except(source.Added).ToArray() };
        var duplicate = Book.Tasks.FirstOrDefault(t=>t.Open && t.Key==ticket.Key && t.Data.RepoId==p.Id &&
            t.Data.SourceBranch==m.SourceBranch && t.Data.SourceOid==m.SourceOid && t.Data.TipOid==m.TipOid && t.Data.BaseOid==m.BaseOid && t.Data.Revision==m.Revision);
        await history.Read("update-ref","refs/pending/"+ticket.Id.ToString("N"),m.TipOid);
        if (duplicate != null)
        {
            Save(ticket with {State=DeliveryState.Replaced,Related=duplicate.Id},"重复交接，沿用原任务");
            return "重复交接";
        }
        Save(ticket,"已收件");
        return $"已收件 {commits.Count} 个提交";
    }

    public void Cancel(Guid id)
    {
        var t = Book.Tasks.Single(t=>t.Id==id);
        Require(t.Open && !t.Locked,"任务不可取消。");
        Save(t with {State=DeliveryState.Cancelled},"人工取消，未发送");
    }

    public async Task<Conflict> Compare(Guid oldId,Guid newId)
    {
        var tasks = Book.Tasks;
        var a = tasks.Single(t=>t.Id==oldId);
        var b = tasks.Single(t=>t.Id==newId);
        Require(a.Open && b.Open && a.Id!=b.Id && !a.Locked && !b.Locked && a.Key==b.Key &&
            a.Data.RepoId==b.Data.RepoId && a.Source==b.Source && a.Data.SourceBranch==b.Data.SourceBranch && a.Data.Revision==b.Data.Revision && Array.IndexOf(tasks,a)<Array.IndexOf(tasks,b),"不允许替代。");
        Current(b);
        var h = new History(b.Repo,Path.Combine(a.Repo,"objects"));
        var delta = await h.Compare(b.Data.TargetBranch,a.Data.TipOid,b.Data.TipOid);
        return new(a,b,delta.Removed,delta.Added);
    }
    public async Task Replace(Conflict approved, bool acknowledgeLoss)
    {
        var c = await Compare(approved.Old.Id,approved.New.Id);
        Require(c.OnlyOld.SequenceEqual(approved.OnlyOld) && c.OnlyNew.SequenceEqual(approved.OnlyNew) &&
            (c.OnlyOld.Length==0 || acknowledgeLoss),"旧提交可能遗漏，请再次核对。");
        Save(c.Old with {State=DeliveryState.Replaced, Related=c.New.Id},
            c.OnlyOld.Length==0 ? "已确认合并替代" : "人工确认保留新任务",replacement:c.New with {Related=c.Old.Id});
    }
}


