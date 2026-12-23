using System.Text.Json;
namespace GitBridge;

public record Activity(Guid Session, Guid Project, string Name, string Branch, string Direction,
    string Status, DateTimeOffset Time, CommitInfo[] Entries, string[] Timeline, string Repo, string Id)
{
    public bool Matches(string query, string project, string branch, string direction, string status, DateTime? since)
    {
        static bool Has(string s,string q) => s.Contains(q,StringComparison.OrdinalIgnoreCase);
        return (since==null || Time.LocalDateTime>=since) && Has(Name,project) && Has(Branch,branch)
            && Has(Direction,direction) && Has(Status,status) &&
            (Has($"{Session:N} {Project:N} {Name} {Branch} {Id} {Status}",query) ||
             Entries.Any(c=>Has($"{c.Oid} {c.Author.Name} {c.Author.Email} {c.Message}",query)));
    }
}

public class Journal(Store store,Role role)
{
    string Folder => Path.Combine(store.Home(role),"activity");
    string Cache(Guid id) => Path.Combine(store.Home(role),"history",id.ToString("N"));
    public async Task Record(Guid session, Changes c, string status)
    {
        var h = new History(c.Repo);
        foreach(var b in c.Branches)
        {
            var entries = new List<CommitInfo>();
            var ids = b.From==null ? new[]{b.To} : b.Added;
            foreach(var page in ids.Chunk(50))
                entries.AddRange((await h.Commits(c.Id,page)).Select(x=>x.Info));
            var now = DateTimeOffset.Now;
            var id = Guid.NewGuid().ToString("N");
            var item = new Activity(session,c.Id,c.Name,b.Branch,role==Role.Client?"获取":"准备",status,now,
                entries.ToArray(),[b.From==null?"首次快照，仅索引分支顶端":b.Summary,b.From??"",b.To],Cache(c.Id),id);
            Store.Save(Path.Combine(Folder,now.ToString("yyyy-MM"),session.ToString("N"),id+".json"),item);
        }
    }
    public void Failure(Plan plan,string direction,string reason)
    {
        var now=DateTimeOffset.Now;
        var id=Guid.NewGuid().ToString("N");
        var item=new Activity(plan.Session,plan.Item.Id,plan.Changes.Name,plan.State?.Branch??string.Join("、",plan.Item.Tips.Keys),
            direction,"未完成 · "+reason,now,[],["请重新检查工作区与回执。"],Cache(plan.Item.Id),id);
        Store.Save(Path.Combine(Folder,now.ToString("yyyy-MM"),plan.Session.ToString("N"),id+".json"),item);
    }
    public Activity[] Read(CancellationToken stop=default)
    {
        var rows=new List<Activity>();
        void Load<T>(string dir,Action<T> add) where T:class
        {
            if(!Directory.Exists(dir)) return;
            foreach(var path in Directory.EnumerateFiles(ProjectFiles.Local(dir),"*.json",
                new EnumerationOptions{RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint,IgnoreInaccessible=false}))
            {
                stop.ThrowIfCancellationRequested();
                try { add(JsonSerializer.Deserialize<T>(File.ReadAllBytes(path)) ?? throw new JsonException()); }
                catch(Exception e) when(e is JsonException or IOException or UnauthorizedAccessException or NullReferenceException)
                {
                    rows.Add(new(default,default,"历史缺失","","","记录无法读取，已保留原件",File.GetLastWriteTime(path),[],[],"",Path.GetFileName(path)));
                }
            }
        }
        Load<Activity>(Folder,a=>{
            if(a.Name==null || a.Branch==null || a.Direction==null || a.Status==null || a.Entries==null ||
                a.Timeline==null || a.Entries.Any(c=>c?.Author==null || c.Oid?.Length is not (40 or 64) || c.RepoId!=a.Project))
                throw new JsonException();
            rows.Add(a with {Repo=Cache(a.Project)});
        });
        if(role==Role.Client)
            Load<Receipt>(Path.Combine(store.Home(role),"sent"),r=>{
                var m=r.Data;
                rows.Add(new(m.SessionId,m.RepoId,r.Name??"未知项目",m.SourceBranch+" → "+m.TargetBranch,"交接",
                    "已交接，待台式机处理",r.Time,r.Summary??[],[m.BaseOid,m.TipOid,..(r.Summary==null?r.Commits:[])],
                    new Snapshots(store).Link(m.RepoId)?.Path??Cache(m.RepoId),m.TransferId.ToString("N")));
            });
        else
        {
            var ledger=new Delivery(store).Book;
            foreach(var t in ledger.Tasks)
            {
                stop.ThrowIfCancellationRequested();
                var m=t.Data;
                var events=ledger.Events.Where(e=>e.Id==t.Id).ToArray();
                rows.Add(new(m.SessionId,m.RepoId,t.Name,m.SourceBranch+" → "+m.TargetBranch,"推送",
                    events.Last().Status,events.Last().Time,t.Commits,
                    [m.BaseOid,m.TipOid,..events.Select(e=>$"{e.Time.LocalDateTime:g}   {e.Status}   本次推送 {e.Count}"),
                    ..(t.Related==null?Array.Empty<string>():new[]{$"关联任务 {t.Related:N}"})],t.Repo,t.Id.ToString("N")));
            }
        }
        return rows.OrderByDescending(a=>a.Time).ToArray();
    }
}
