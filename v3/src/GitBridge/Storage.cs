using System.Security.Cryptography;
using System.Text.Json;
namespace GitBridge;

public record CandidateFile(string Path,long Bytes,string Hash,string Reason,long Stamp);
public record Inventory(Dictionary<string,long> Sizes,CandidateFile[] Candidates,long Free,int Open);
public class Storage(Store store)
{
    public static bool Stop(Exception e) => e is IOException and not GitOperationException || e.Message.Contains("空间不足") || e is UnauthorizedAccessException;
    public const long Reserve=128L*1024*1024;
    string Root => Path.GetDirectoryName(Snapshots.Index(store))!;
    public static long Free(string path) => new DriveInfo(Path.GetPathRoot(path)!).AvailableFreeSpace;
    public static void RequireSpace(string path,long estimate)
    {
        var free=Free(path);
        if(estimate<0 || free-Reserve<estimate)
            throw new InvalidDataException($"{Path.GetPathRoot(path)} 空间不足，需 {estimate:N0} 字节，另留 128 MiB，剩余 {free:N0}。请先管理存储。");
    }
    public static long Size(string path)
    {
        if(!Directory.Exists(path)) return 0;
        return Directory.EnumerateFiles(ProjectFiles.Local(path),"*",new EnumerationOptions{
            RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint,IgnoreInaccessible=false
        }).Sum(f=>new FileInfo(f).Length);
    }
    public Inventory Scan(Role role,int days=0)
    {
        var home=store.Home(role);
        var bundles=Path.Combine(Root,"bundles");
        var book=new Delivery(store).Book;
        var sizes=new Dictionary<string,long>();
        var repos=role==Role.Server ? new ServerProjects(store).All.Select(p=>p.Source).Where(p=>!ServerProjects.IsGitHub(p))
            : new ClientProjects(store).Settings.Bindings.Select(b=>new Snapshots(store).Link(b.Id)?.Path).OfType<string>();
        sizes["正式仓库（只读统计）"]=repos.Distinct(StringComparer.OrdinalIgnoreCase).Sum(Size);
        sizes["未决任务对象"]=book.Tasks.Where(t=>t.Open).Sum(t=>Size(t.Repo));
        sizes["本机交换包"]=Size(bundles)+Size(Path.Combine(Root,"inbox"));
        sizes["已结束任务与未归类对象（保留）"]=Math.Max(0,Size(Path.Combine(store.Home(Role.Server),"pending"))-sizes["未决任务对象"]);
        sizes["历史与对象缓存"]=Size(Path.Combine(home,"history"))+Size(Path.Combine(home,"activity"))+Size(Path.Combine(home,"sent"))+(role==Role.Server && File.Exists(Path.Combine(home,"deliveries.json")) ? new FileInfo(Path.Combine(home,"deliveries.json")).Length : 0);
        sizes["封存与审批"]=Size(Path.Combine(store.Home(Role.Server),"sessions"));
        return new(sizes,Eligible(role,days).ToArray(),Free(home),book.Tasks.Count(t=>t.Open));
    }
    IEnumerable<CandidateFile> Eligible(Role role,int days)
    {
        if(Enum.GetValues<Role>().Any(r=>store.Pending(r)!=null || File.Exists(Path.Combine(store.Home(r),"interrupted.json")))) yield break;
        var book=new Delivery(store).Book;
        if(!File.Exists(Snapshots.Index(store)) && Directory.Exists(Path.Combine(Root,"bundles"))) yield break;
        var current=ProjectFiles.Read(Snapshots.Index(store),new Batch(Guid.Empty,[]));
        var open=book.Tasks.Where(t=>t.Open).ToArray();
        var sessions=Path.Combine(store.Home(Role.Server),"sessions");
        if(role==Role.Server && Directory.Exists(sessions))
        {
            var seen=new HashSet<Guid>();
            foreach(var dir in Directory.EnumerateDirectories(ProjectFiles.Local(sessions)))
            {
                if(!Guid.TryParseExact(Path.GetFileName(dir),"N",out var id) || !Directory.Exists(Path.Combine(dir,"sealed"))
                    || Directory.Exists(Path.Combine(Root,"inbox",id.ToString("N")))) continue;
                var file=Path.Combine(ProjectFiles.Local(dir),"approval.json");
                if(!File.Exists(file) || File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint)) continue;
                var approval=JsonSerializer.Deserialize<Approval>(File.ReadAllBytes(file))!;
                if(approval.Batch.Session!=id || id==current.Session) continue;
                foreach(var item in approval.Batch.Items)
                {
                    if(current.Items.Any(i=>i.Id==item.Id) || open.Any(t=>t.Data.RepoId==item.Id) || seen.Contains(item.Id)) continue;
                    var path=Path.Combine(Root,"bundles",$"{item.Id:N}.bundle");
                    if(Check(path,"已封存且不在当前清单") is {} c && c.Hash==item.Sha256 && c.Bytes==item.Bytes)
                    { seen.Add(item.Id); yield return c; }
                }
            }
        }
        var history=Path.Combine(store.Home(role),"activity");
        if(days<=0 || !Directory.Exists(history)) yield break;
        foreach(var path in Directory.EnumerateFiles(ProjectFiles.Local(history),"*.json",new EnumerationOptions{
            RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint}))
        {
            if(!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path),"N",out _)) continue;
            if(Check(path,"超过保留期的独立摘要") is not {} c) continue;
            Activity? a;
            try { a=JsonSerializer.Deserialize<Activity>(File.ReadAllBytes(path)); } catch(JsonException){ continue; }
            if(a==null || a.Session==current.Session || open.Any(t=>t.Data.SessionId==a.Session) ||
                a.Time>=DateTimeOffset.Now.AddDays(-days) || !(role==Role.Server?a.Direction=="准备":a.Direction is "获取" or "交接") ||
                path!=Path.Combine(history,a.Time.ToString("yyyy-MM"),a.Session.ToString("N"),a.Id+".json")) continue;
            yield return c;
        }
    }
    static CandidateFile? Check(string path,string reason)
    {
        var file=new FileInfo(path);
        if(!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
        ProjectFiles.Local(file.DirectoryName!);
        using var stream=file.OpenRead();
        return new(path,stream.Length,Convert.ToHexString(SHA256.HashData(stream)),reason,file.LastWriteTimeUtc.Ticks);
    }
    public int Clean(Role role,int days,CandidateFile[] requested,Func<bool>? stop=null)
    {
        var count=0;
        var allowed=Eligible(role,days).ToHashSet();
        foreach(var c in requested)
        {
            if(stop?.Invoke()==true) break;
            if(!allowed.Remove(c) || Enum.GetValues<Role>().Any(r=>store.Pending(r)!=null) || Check(c.Path,c.Reason)!=c) continue;
            try
            {
                File.Delete(c.Path);
                count++;
                Store.Save(Path.Combine(store.Home(role),"cleanup",Guid.NewGuid().ToString("N")+".json"),new { c.Hash,c.Bytes,c.Reason,Time=DateTimeOffset.UtcNow });
            }
            catch(UnauthorizedAccessException) { continue; }
        }
        return count;
    }
}
