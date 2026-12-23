using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GitBridge;

public record Offer(Plan Plan, string Target, string Base, string[] All, string[] Existing)
{
    public bool Cross => Plan.State!.Branch != Target;
}
public record Manifest(int Version, Guid SessionId, Guid RepoId, int Revision, Guid TransferId,
    string SourceBranch, string SourceOid, string TargetBranch, string BaseOid, string TipOid, long Bytes, string Sha256);
public record Approval(Batch Batch, Project[] Projects, Dictionary<Guid,string> Identities);
public record Receipt(Manifest Data, DateTimeOffset Time, string[] Commits, string? Name=null, CommitInfo[]? Summary=null);

public partial class Delivery(Store store)
{
    static readonly JsonSerializerOptions Format = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false
    };
    static string Session(Store s, Guid id) => Path.Combine(s.Home(Role.Server), "sessions", id.ToString("N"));
    static string Inbox(Store s, Guid id) => Path.Combine(Path.GetDirectoryName(Snapshots.Index(s))!, "inbox", id.ToString("N"));
    static string Head(string b) => "refs/heads/" + b;
    static string Digest(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
    static async Task<string> Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream));
    }
    static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidDataException(reason);
    }
    static string Regular(string folder,string name,long limit)
    {
        var file = new FileInfo(Path.Combine(folder,name));
        Require(file.Exists && !file.Attributes.HasFlag(FileAttributes.ReparsePoint) && file.Length > 0 && file.Length <= limit,
            "文件缺失、链接或超出范围。");
        return file.FullName;
    }
    static void Write(string path, byte[] data)
    {
        using var f = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        f.Write(data);
        f.Flush(true);
    }
    static string Identity(string path)
    {
        if (ServerProjects.IsGitHub(path)) return "";
        ProjectFiles.Local(path);
        if (!File.Exists(Path.Combine(path,"HEAD")) || !Directory.Exists(Path.Combine(path,"objects"))) return "";
        return Workspace.DirectoryIdentity(path);
    }
    public static void Authorize(Store store, Batch batch, Project[] selected)
    {
        var dir = Session(store,batch.Session);
        Store.Save(Path.Combine(dir,"approval.json"),new Approval(batch,selected,selected.ToDictionary(p=>p.Id,p=>Identity(p.Source))));
        foreach (var p in selected.Where(p => p.Branches.Any(b=>b.Target != null)))
            Directory.CreateDirectory(Path.Combine(Inbox(store,batch.Session),p.Id.ToString("N")));
    }

    public async Task<Offer?> Preview(Plan p)
    {
        if (p.State == null || p.State.Block != "" || p.Local == null || p.Local.Added.Length != 0 ||
            p.Local.Removed.Length == 0 || !p.CanImport) return null;
        var project = new ClientProjects(store).Discover().Single(x=>x.Id==p.Item.Id);
        var target = project.Branches.Single(b=>b.Name==p.State.Branch).Target;
        if (target == null || !p.Item.Tips.TryGetValue(target,out var baseline)) return null;
        var history = new History(p.Changes.Repo,p.Changes.Alternate);
        var range = await history.Compare(target,baseline,p.State.Head);
        if (range.Removed.Length != 0 || range.Added.Length == 0) return null;
        return new(p,target,baseline,range.Added,range.Added.Except(p.Local.Removed).ToArray());
    }

    async Task Recheck(Offer offer)
    {
        var p = offer.Plan;
        var fresh = (await new Snapshots(store).Preview(p.Session,p.Item.Id)).Single();
        var check = await Preview(fresh);
        Require(check != null && fresh.State == p.State && fresh.Target == p.Target && fresh.Item.Revision == p.Item.Revision &&
            fresh.Local!.To == p.Local!.To && check.Target == offer.Target && check.Base == offer.Base &&
            check.All.SequenceEqual(offer.All), "提交、目标或规则已变化，请重新预览。");
    }

    public async Task<Receipt> Send(Offer offer, bool crossConfirmed)
    {
        Require(!offer.Cross || crossConfirmed,"跨分支必须确认全部目标提交。");
        await Recheck(offer);
        var p = offer.Plan;
        var state = p.State!;
        var folder = ProjectFiles.Local(Path.Combine(Inbox(store,p.Session),p.Item.Id.ToString("N")));
        var token = Digest(System.Text.Encoding.UTF8.GetBytes($"{p.Session:N}/{p.Item.Id:N}/{state.Branch}/{offer.Target}/{state.Head}"));
        var transfer = Guid.ParseExact(token[..32],"N");
        var final = Path.Combine(folder,transfer.ToString("N"));
        var receiptFile = Path.Combine(store.Home(Role.Client),"sent",transfer.ToString("N")+".json");
        var stage = Path.Combine(store.Home(Role.Client),"outgoing",Guid.NewGuid().ToString("N"));
        Storage.RequireSpace(stage,checked(p.Item.Bytes*2));
        Directory.CreateDirectory(stage);
        try
        {
            var bundle = Path.Combine(stage,"changes.bundle");
            var history = new History(p.Changes.Repo,p.Changes.Alternate);
            // The private cache has the approved base even if the old workspace has no tracking refs.
            var localRef = "refs/heads/" + state.Branch;
            await history.Read("update-ref",localRef,state.Head);
            try
            {
                await history.Read("bundle","create",bundle,localRef,"^"+offer.Base);
                Require(await history.Read("bundle","list-heads",bundle) == state.Head+" "+localRef,"包内引用不符。");
            }
            finally { await history.Read("update-ref","-d",localRef,state.Head); }
            var m = new Manifest(3,p.Session,p.Item.Id,p.Item.Revision,transfer,state.Branch,p.Local!.To,
                offer.Target,offer.Base,state.Head,new FileInfo(bundle).Length,await Hash(bundle));
            var data = JsonSerializer.SerializeToUtf8Bytes(m,Format);
            Write(Path.Combine(stage,"manifest.json"),data);
            Require(await Hash(bundle) == m.Sha256 && File.ReadAllBytes(Path.Combine(stage,"manifest.json")).SequenceEqual(data),
                "回读校验失败。");
            var metadata = new List<CommitInfo>();
            foreach (var page in offer.All.Chunk(50))
                metadata.AddRange((await history.Commits(p.Item.Id,page)).Select(row=>row.Info));
            await Recheck(offer);
            if (Directory.Exists(final))
            {
                ProjectFiles.Local(final);
                Require(Directory.EnumerateFileSystemEntries(final).Count()==3,"收件目录异常。");
                Require(File.ReadAllBytes(Regular(final,"manifest.json",65536)).SequenceEqual(data) &&
                    await Hash(Regular(final,"changes.bundle",m.Bytes)) == m.Sha256 &&
                    File.ReadAllText(Regular(final,"READY",128)) == Digest(data),"同一交接编号内容不同。");
            }
            else
            {
                Require(!Directory.EnumerateFileSystemEntries(folder).Any(),"本项目已有交接，请在下一轮重新核对。");
                Write(Path.Combine(stage,"READY"),System.Text.Encoding.ASCII.GetBytes(Digest(data)));
                Directory.Move(stage,final);
            }
            var receipt = new Receipt(m,DateTimeOffset.UtcNow,offer.All,p.Changes.Name,metadata.ToArray());
            Store.Save(receiptFile,receipt);
            return receipt;
        }
        finally
        {
            if (Directory.Exists(stage))
            {
                foreach (var name in new[]{"READY","manifest.json","changes.bundle"}) File.Delete(Path.Combine(stage,name));
                Directory.Delete(stage);
            }
        }
    }
}

