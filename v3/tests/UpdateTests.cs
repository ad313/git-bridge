using GitBridge;

static class UpdateTests
{
    public static async Task Run(string root, Action<bool,string> check)
    {
        var git = new GitRunner(true);
        var store = new Store(Path.Combine(root, "update"));
        var work = Directory.CreateDirectory(store.Home(Role.Server)).FullName;
        var dest = Directory.CreateDirectory(Path.Combine(root, "代码")).FullName;
        var repo = Path.Combine(dest, "样例");
        var source = Directory.CreateDirectory(Path.Combine(root,"upstream")).FullName;
        Task<string> G(params string[] args) => git.Run(source, default, args);
        Task<string> C(params string[] args) => git.Run(repo, default, args);
        async Task<string> Commit(string label)
        {
            await G("add","-A");
            await G("commit","-m",label,"-m","中文正文\n第三行");
            return await G("rev-parse","HEAD");
        }
        await G("init","-b","main");
        File.WriteAllText(Path.Combine(source,".gitignore"),"ignored/\n");
        File.WriteAllText(Path.Combine(source,"甲.txt"),"a\n");
        File.WriteAllBytes(Path.Combine(source,"binary"),[0,1,2]);
        var first = await Commit("起点");
        await G("branch","test");
        var server = new ServerProjects(store);
        var candidate = await server.Probe(source);
        var id = Guid.NewGuid();
        server.Save(candidate,new(id,source,"样例",0,true,"main",[new("main",null,true),new("test",null,true)]));
        var sync = new Snapshots(store);
        var client = new ClientProjects(store);
        var initial = await sync.Prepare();
        client.Save(dest,client.Discover(),[id]);
        var plan = (await sync.Preview(initial.Session)).Single();
        check(plan.State == null && plan.Changes.Unique.Length == 0,"first separate");
        await sync.Apply(plan);
        var reader = new History(repo);
        var info = (await reader.Commits(id,[first])).Single().Info;
        var files = await reader.Diff(info);
        check(info.Message.Contains("中文正文\n第三行") && info.Author.Time.Offset.TotalHours == 8 &&
            info.Committer.Time.Offset == TimeSpan.Zero && info.Author.Name != info.Committer.Name &&
            files.Single(f => f.Path == "binary").Added == null && files.Single(f => f.Path == "甲.txt").Added == 1, "root metadata + binary");
        File.Move(Path.Combine(source,"甲.txt"),Path.Combine(source,"乙.txt"));
        File.Delete(Path.Combine(source,"binary"));
        File.WriteAllText(Path.Combine(source,"file"),"first\n");
        var next = await Commit("重命名");
        await G("branch","-f","test",next);
        await sync.Prepare();
        check(sync.PreparedChanges.Single().Unique.SequenceEqual([next]),"branch dedup");
        var batch = await sync.Prepare();
        async Task<Plan> Preview() => (await sync.Preview(batch.Session)).Single();
        var ready = await Preview();
        var dirtyFile = Path.Combine(repo, "甲.txt");
        var original = File.ReadAllBytes(dirtyFile);
        File.AppendAllText(dirtyFile,"private");
        check(!(await Preview()).CanImport && File.ReadAllText(dirtyFile).EndsWith("private"), "dirty preserved");
        File.WriteAllBytes(dirtyFile,original);
        await C("switch","--detach",first);
        check(!(await Preview()).CanImport, "detached blocked");
        await C("switch","main");
        ready = await Preview();
        check(ready.Advance && ready.Changes.Unique.SequenceEqual([next]) && sync.PreparedChanges.Single().Unique.Length == 0,
            "separate server/client baselines " + ready.Message);
        async Task RejectStale()
        {
            try { await sync.Apply(ready); throw new Exception("stale accepted"); }
            catch (InvalidDataException) { check(await C("rev-parse","HEAD") == first, "stale rejected"); }
        }
        var busy = Path.Combine(repo,".git","rebase-merge");
        Directory.CreateDirectory(busy);
        await RejectStale();
        Directory.Delete(busy);
        await C("switch","test");
        await RejectStale();
        await C("switch","main");
        var draft = Path.Combine(repo,"draft");
        File.WriteAllText(draft,"mine");
        check(!(await Preview()).Advance,"untracked");
        await C("add","draft");
        await RejectStale();
        await C("restore","--staged","draft");
        File.Delete(draft);
        ready = await Preview();
        check((await sync.Apply(ready)).StartsWith("已快进") && await C("rev-parse","HEAD") == next &&
            await C("rev-parse","test") == first && await C("remote") == "", "safe ff");
        var detail = (await reader.Commits(id,[next,first])).First();
        var diff = await reader.Diff(detail.Info);
        check(diff.Any(f => f.OldPath == "甲.txt" && f.Path == "乙.txt") && diff.Any(f => f.Status == "D") &&
            diff.Any(f => f.Status == "A") && (await Preview()).Message == "已是最新", "rename/delete/add + unchanged");
        Directory.CreateDirectory(Path.Combine(source,"ignored"));
        File.WriteAllText(Path.Combine(source,"ignored","mine"),"theirs");
        await G("add","-f","ignored/mine");
        File.AppendAllText(Path.Combine(source,"file"),"line\n");
        var third = await Commit("修改");
        batch = await sync.Prepare();
        var localFile = Path.Combine(Directory.CreateDirectory(Path.Combine(repo,"ignored")).FullName,"mine");
        File.WriteAllText(localFile,"private");
        var blocked = await Preview();
        check(!blocked.Advance && blocked.Message.Contains("冲突") && File.ReadAllText(localFile) == "private","ignored path preserved");
        File.Delete(localFile);
        var otherCase = Path.Combine(repo,"ignored","MINE");
        File.WriteAllText(otherCase,"keep");
        var caseConflict = await Preview();
        check(!caseConflict.CanImport && caseConflict.Message.Contains("大小写"), "case conflict");
        File.Delete(otherCase);
        ready = await Preview();
        check(ready.Advance,"retry after conflict");
        await sync.Apply(ready);
        check((await reader.Diff((await reader.Commits(id,[third])).Single().Info)).Any(f=>f.Status=="M" && f.Added==1),"modified line count");
        await C("commit","--allow-empty","-m","本地");
        var local = await C("rev-parse","HEAD");
        check((await Preview()).Message.Contains("领先"),"ahead");
        File.WriteAllText(Path.Combine(source,"other"),"other");
        await Commit("分叉");
        batch = await sync.Prepare();
        var fork = await Preview();
        check(!fork.Advance && fork.Local!.Removed.Single() == local && fork.Local.Added.Length == 1 &&
            (await sync.Apply(fork)).Contains("分叉") && await C("rev-parse","HEAD") == local, "diverged preserved");
        await G("commit","--amend","-m","改写");
        batch = await sync.Prepare();
        check((await Preview()).Message.Contains("重写") && sync.PreparedChanges.Single().Branches[0].Removed.Length == 1,"rewrite");
        var expectedLast = sync.PreparedChanges.Single().Branches[0].To;
        await G("branch","-D","test");
        try { await sync.Prepare(); throw new Exception("missing branch"); } catch (InvalidDataException) { }
        await G("branch","test",next);
        await sync.Prepare();
        check(sync.PreparedChanges.Single().Branches[0].From == expectedLast && sync.PreparedChanges.Single().Unique.Length == 0, "failed prepare baseline");
        var legacy = Directory.CreateDirectory(Path.Combine(root, "旧目录")).FullName;
        var existing = Path.Combine(legacy,"旧版代码");
        await git.Run(legacy,default,"clone","--no-local",source,existing);
        File.WriteAllText(Path.Combine(existing,"note"),"local");
        var old = new Store(Path.Combine(root,"old-store"));
        Directory.CreateDirectory(old.Home(Role.Server));
        var oldServer = new ServerProjects(old);
        oldServer.Save(candidate,server.All.Single());
        var oldSync = new Snapshots(old);
        var legacyBatch = await oldSync.Prepare();
        var oldClient = new ClientProjects(old);
        try { oldClient.Save(legacy,oldClient.Discover(),[id],new Dictionary<Guid,string>{{id,".."}}); throw new Exception("escape"); }
        catch (InvalidDataException) { check(true,"folder boundary"); }
        oldClient.Save(legacy,oldClient.Discover(),[id],new Dictionary<Guid,string>{{id,"旧版代码"}});
        await git.Run(existing,default,"update-ref",$"refs/bridge/{id:N}/main",first);
        await git.Run(existing,default,"add","note");
        File.AppendAllText(Path.Combine(existing,"note"),"-changed");
        var originalIndex = File.ReadAllBytes(Path.Combine(existing,".git","index"));
        var before = await git.Run(existing,default,"show-ref");
        var binding = (await oldSync.Preview(legacyBatch.Session)).Single();
        check(binding.Bind && oldSync.Link(id)==null,"legacy preview only");
        await oldSync.Bind(binding,id.ToString("N")[..8]);
        check(oldSync.Link(id)?.Namespace is Guid space && space != id,"legacy isolated namespace");
        check(await git.Run(existing,default,"show-ref") == before && await git.Run(existing,default,"remote")=="origin"
            && File.ReadAllText(Path.Combine(existing,"note"))=="local-changed" && originalIndex.SequenceEqual(File.ReadAllBytes(Path.Combine(existing,".git","index"))), "bind preserves legacy");
    }
}


