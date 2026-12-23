using System.Security.Cryptography;

namespace GitBridge;

public partial class Snapshots
{
    string Map(Guid id) => Path.Combine(store.Home(Role.Client), $"binding-{id:N}.json");
    public LinkState? Link(Guid id) => File.Exists(Map(id)) ?
        ProjectFiles.Read(Map(id), new LinkState(id, "", "", new(), "")) : null;
    void Record(LinkState link) => Store.Save(Map(link.Id), link);
    string Prepared => Path.Combine(store.Home(Role.Server), "prepared.json");
    public Changes[] PreparedChanges { get; private set; } = [];
    string Cache(Role role, Guid id) => Path.Combine(store.Home(role), "history", id.ToString("N"));
    static string Track(Guid id, string b) => $"refs/bridge/{id:N}/{b}";

    readonly HashSet<(Role, Guid, string)> verified = new();
    async Task<History> CacheBundle(Role role, Frozen item, string? alternate = null)
    {
        var source = Bundle(item.Id);
        var cache = Cache(role, item.Id);
        ProjectFiles.Local(Path.GetDirectoryName(source)!);
        if (File.GetAttributes(source).HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException("快照不能是链接。");
        using var stream = File.OpenRead(source);
        if (stream.Length != item.Bytes || Convert.ToHexString(await SHA256.HashDataAsync(stream)) != item.Sha256)
            throw new InvalidDataException("快照校验失败。");
        Storage.RequireSpace(cache,checked(item.Bytes*2));
        ProjectFiles.Local(Directory.CreateDirectory(cache).FullName);
        if (!File.Exists(Path.Combine(cache, "HEAD"))) await Git(cache, "init", "--bare", "--template=");
        if (verified.Contains((role,item.Id,item.Sha256))) return new(cache, alternate);
        var heads = (await Git(cache, "bundle", "list-heads", source)).Split('\n').Select(l => l.TrimEnd());
        if (!heads.ToHashSet().SetEquals(item.Tips.Select(t => $"{t.Value} {Head(t.Key)}")))
            throw new InvalidDataException("分支范围已改变。");
        await Git(cache, ["fetch", "--no-tags", "--no-recurse-submodules", "--no-auto-maintenance", source,
            ..item.Tips.DistinctBy(t => t.Value).Select(t => $"{Head(t.Key)}:refs/snapshots/{t.Value}")]);
        verified.Add((role,item.Id,item.Sha256));
        return new(cache, alternate);
    }

    async Task PrepareHistory(Batch batch, Project[] selected)
    {
        var last = ProjectFiles.Read(Prepared, new Dictionary<Guid, Dictionary<string,string>>());
        var changes = new List<Changes>();
        foreach (var item in batch.Items)
        {
            var history = await CacheBundle(Role.Server, item);
            changes.Add(await history.CompareAll(selected.Single(p => p.Id == item.Id).Name, item, last.GetValueOrDefault(item.Id)));
            last[item.Id] = item.Tips;
        }
        PreparedChanges = changes.ToArray();
        Delivery.Authorize(store, batch, selected);
        Store.Save(Index(store), batch);
        Store.Save(Prepared, last);
        foreach(var c in PreparedChanges) await new Journal(store,Role.Server).Record(batch.Session,c,"快照已就绪");
    }

    static readonly SemaphoreSlim PreviewLock=new(1,1);
    public Task<Plan[]> Preview(Guid session, Guid? only = null) => PreviewSelection(session,only,null,default);

    internal async Task<Plan[]> PreviewSelection(Guid session,Guid? only,ClientSettings? proposed,CancellationToken stop)
    {
        await PreviewLock.WaitAsync(stop);
        try { return await Evaluate(session,only,proposed,stop); }
        finally { PreviewLock.Release(); }
    }

    async Task<Plan[]> Evaluate(Guid session,Guid? only,ClientSettings? proposed,CancellationToken stop)
    {
        var client = new ClientProjects(store);
        var projects = client.Discover();
        var settings = proposed ?? client.Settings;
        var root = ProjectFiles.Local(settings.Root);
        var batch = ProjectFiles.Read(Index(store), new Batch(Guid.Empty, []));
        if (session == Guid.Empty || session != batch.Session) throw new InvalidDataException("快照已更新，请刷新。");
        var results = new List<Plan>();
        foreach (var binding in (proposed?.Bindings ?? client.Merge(projects)).Where(b => b.Selected && (only == null || b.Id == only)))
        {
            stop.ThrowIfCancellationRequested();
            var project = projects.SingleOrDefault(p => p.Id == binding.Id);
            if (project == null) continue;
            var item = batch.Items.Single(b => b.Id == project.Id && b.Revision == project.Revision);
            var target = Path.Combine(root, binding.Folder);
            try
            {
                var link = Link(item.Id);
                var exists = Directory.Exists(target);
                if (link != null && (!exists || link.Path != target || link.Identity != Workspace.Identity(target)))
                    throw new InvalidDataException($"{project.Name} 的路径或仓库身份已改变，请核对原工作根。");
                var state = exists ? await Workspace.Inspect(target) : null;
                var history = await CacheBundle(Role.Client, item, exists ? Path.Combine(target, ".git", "objects") : null);
                var changes = await history.CompareAll(project.Name, item, link?.Imported);
                Plan Base(string msg) => new(session, item, target, changes, state, null, msg, false, false);
                if (state == null) { results.Add(Base("首次获取")); continue; }
                if (!item.Tips.TryGetValue(state.Branch, out var tip))
                {
                    results.Add(Base(state.Block != "" ? state.Block : "当前分支未获准获取，保留现场"));
                    continue;
                }
                var local = await history.Compare(state.Branch, state.Head, tip);
                if (link == null)
                {
                    var common = "";
                    try { common = await history.Read("merge-base", state.Head, tip); }
                    catch (IOException) { }
                    var duplicate = Directory.EnumerateFiles(store.Home(Role.Client), "binding-*.json")
                        .Select(f => ProjectFiles.Read(f, new LinkState(Guid.Empty,"","",new(),"")))
                        .Any(l => l.Identity == state.Identity || l.Path.Equals(target, StringComparison.OrdinalIgnoreCase));
                    var ambiguous = batch.Items.Any(i => i.Id != item.Id && i.Tips.Values.Intersect(item.Tips.Values).Any());

                    var reason = duplicate ? "仓库已经绑定" : common == "" ? "无可验证共同历史" : ambiguous ? "存在同源项目，身份不明确" :
                        "";
                    results.Add(Base(reason == "" ? "需核对并绑定已有仓库" : reason) with
                        { Bind = reason == "", Local = local, Common = common });
                    continue;
                }
                var block = state.Block;
                if (block == "" && changes.Branches.Any(b => b.Removed.Length != 0))
                    block = "检测到历史重写，请人工核对";
                if (block == "" && local.Removed.Length > 0)
                    block = local.Added.Length > 0 ? "分支已分叉，请在 IDE 整合" : "本地领先，保留提交";
                if (block == "" && local.Added.Length > 0) block = await Workspace.CheckPaths(target, history, local);
                var advance = block == "" && local.Added.Length > 0;
                results.Add(Base(block != "" ? block : advance ? $"可快进 {local.Added.Length} 个提交" : "已是最新")
                    with { Local = local, Advance = advance });
            }
            catch (Exception ex) when (only == null && ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                if(Storage.Stop(ex)) throw;
                var message = ex is InvalidDataException ? ex.Message : "无法核实仓库或快照，请检查路径和 Git 状态";
                results.Add(new(session,item,target,new(item.Id,project.Name,"",[]),null,null,message,false,false));
            }
        }
        if (results.Count == 0) throw new InvalidDataException("请选择项目。");
        return results.ToArray();
    }

    async Task<Plan> Recheck(Plan previous)
    {
        var current = (await Preview(previous.Session, previous.Item.Id)).SingleOrDefault(p => p.Item.Id == previous.Item.Id);
        if (current == null || current.State != previous.State || current.Target != previous.Target ||
            current.Advance != previous.Advance || current.Bind != previous.Bind || current.Local?.To != previous.Local?.To ||
            current.Item.Sha256 != previous.Item.Sha256 || current.Message != previous.Message)
            throw new InvalidDataException("预览后仓库状态已变化，请重新检查。");
        return current;
    }

    public async Task Bind(Plan previous, string confirmedId)
    {
        var plan = await Recheck(previous);
        if (!plan.Bind || confirmedId != plan.Item.Id.ToString("N")[..8])
            throw new InvalidDataException("请核对项目身份。");
        var space = Guid.NewGuid();
        if (await Workspace.Git(plan.Target, "for-each-ref", "--format=%(refname)", $"refs/bridge/{space:N}") != "")
            throw new InvalidDataException("跟踪引用冲突，请重新核对。");
        Record(new(plan.Item.Id, plan.Target, plan.State!.Identity, new(), "已绑定，尚未导入", space));
    }

    public async Task<string> Apply(Plan previous, Action<string>? progress = null)
    {
        var plan = await Recheck(previous);
        if (plan.State == null)
        {
            await Import(plan.Session, progress, plan.Item.Id);
            return "首次获取完成";
        }
        var item = plan.Item;
        var target = plan.Target;
        var state = plan.State;
        var link = Link(item.Id);
        if (link == null || plan.Local == null || state.Block != "" || plan.Changes.Branches.Any(b => b.Removed.Length != 0))
            return plan.Message;
        if (!plan.CanImport) return plan.Message;
        if (!plan.Advance && item.Tips.All(t => link.Imported.GetValueOrDefault(t.Key) == t.Value)) return plan.Message;
        var updated = link.Imported.ToDictionary();
        var instructions = "";
        foreach (var (branch, oid) in item.Tips)
        {
            var expected = link.Imported.GetValueOrDefault(branch) ?? new string('0', oid.Length);
            instructions += $"update {Track(link.Namespace ?? item.Id,branch)} {oid} {expected}\n";
            updated[branch] = oid;
        }
        Storage.RequireSpace(target,checked(item.Bytes*2));
        using var locked = File.OpenRead(Bundle(item.Id));
        if (Convert.ToHexString(await SHA256.HashDataAsync(locked)) != item.Sha256)
            throw new InvalidDataException("快照已变化。");
        if (await Workspace.Inspect(target) != state) throw new InvalidDataException("工作区已变化。");
        await Workspace.Git(target, "bundle", "unbundle", Bundle(item.Id));
        await new GitRunner(true, input: instructions).Run(target, default, "-c", "core.hooksPath=NUL", "update-ref", "--stdin");
        link = link with { Imported = updated, Result = plan.Advance ? "跟踪引用已导入，待快进" : plan.Message };
        Record(link);
        await new Journal(store,Role.Client).Record(plan.Session,plan.Changes,link.Result);
        if (!plan.Advance) return plan.Message;
        var delta = plan.Local;
        var conflict = await Workspace.CheckPaths(target, new History(plan.Changes.Repo, plan.Changes.Alternate), delta);
        if (conflict != "" || await Workspace.Inspect(target) != state)
            throw new InvalidDataException("快进前现场发生变化，已停止，请重新预览。");
        try
        {
            await Workspace.Git(target, "merge", "--ff-only", "--no-overwrite-ignore", "--no-edit", delta.To);
        }
        catch (IOException)
        {
            var actual = await Workspace.Inspect(target);
            Record(link with { Result = $"快进未确认：{actual.Branch} {actual.Head} {actual.Block}" });
            throw new InvalidDataException("快进未确认，已保留现场。请检查 HEAD 和工作区。");
        }
        var after = await Workspace.Inspect(target);
        if (after.Head != delta.To || after.Branch != state.Branch || after.Identity != state.Identity || after.Block != "")
            throw new InvalidDataException("快进后状态异常，请检查工作区。");
        Record(link with { Result = "已快进" });
        await new Journal(store,Role.Client).Record(plan.Session,plan.Changes,"本地已更新");
        return $"已快进 {delta.Added.Length} 个提交";
    }
}




