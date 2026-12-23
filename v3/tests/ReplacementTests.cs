using GitBridge;

static class ReplacementTests
{
    public static async Task Run(string root,Action<bool,string> check)
    {
        var store=new Store(root);
        var server=new ServerProjects(store);
        var git=new GitRunner(true);
        var source=Directory.CreateDirectory(Path.Combine(root,"source.git")).FullName;
        await git.Run(source,default,"init","--bare","-b","dev");
        var repo=Directory.CreateDirectory(Path.Combine(root,"rebased")).FullName;
        Task<string> G(params string[] args)=>git.Run(repo,default,args);
        await G("init","-b","dev");
        await G("commit","--allow-empty","-m","base");
        var baseline=await G("rev-parse","HEAD");
        await G("commit","--allow-empty","-m","before");
        var before=await G("rev-parse","HEAD");
        await G("commit","--amend","--allow-empty","-m","after");
        var after=await G("rev-parse","HEAD");
        var id=Guid.NewGuid();
        server.Write([new(id,source,"project",1,true,"dev",[new("dev","dev",false)])]);
        async Task<Ticket> Sample(string tip)
        {
            var m=new Manifest(3,Guid.NewGuid(),id,1,Guid.NewGuid(),"dev",baseline,"dev",baseline,tip,1,"test");
            var rows=await new History(repo).Commits(id,[tip]);
            return new(m,"project",source,Workspace.DirectoryIdentity(source),repo,[rows[0].Info],[]);
        }
        var old=await Sample(before);
        var newer=await Sample(after);
        Store.Save(Path.Combine(store.Home(Role.Server),"deliveries.json"),new Ledger([old,newer],[]));
        var delivery=new Delivery(store);
        var comparison=await delivery.Compare(old.Id,newer.Id);
        check(comparison.OnlyOld.SequenceEqual([before]) && comparison.OnlyNew.SequenceEqual([after]),"rebase two ranges");
        try { await delivery.Replace(comparison,false);throw new Exception("replacement implicit"); }
        catch (InvalidDataException) {check(delivery.Book.Tasks.All(t=>t.Open),"explicit confirmation required");}
        await delivery.Replace(comparison,true);
        var reloaded=new Delivery(store);
        check(reloaded.Book.Tasks.Single(t=>t.Open).Id==newer.Id && reloaded.Book.Tasks.First().Related==newer.Id,
            "manual replacement durable");
        File.SetAttributes(Path.Combine(repo,".git","objects",before[..2],before[2..]), FileAttributes.Normal);
        File.Delete(Path.Combine(repo,".git","objects",before[..2],before[2..]));
        var cached=reloaded.Book.Tasks.First().Commits.Single();
        check(cached.Title=="before" && cached.Oid==before,"offline summary");
    }
}


