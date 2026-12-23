using GitBridge;
using System.Security.Cryptography;
static class UsabilityTests
{
    public static async Task Run(string root,Action<bool,string> check)
    {
        var store=new Store(root);
        var server=store.Home(Role.Server);
        var repo=Directory.CreateDirectory(Path.Combine(root,"中文 测试目录")).FullName;
        var git=new GitRunner(true);
        await git.Run(repo,default,"init","-b","main");
        await git.Run(repo,default,"commit","--allow-empty","-m","修复订单显示");
        var tip=await git.Run(repo,default,"rev-parse","HEAD");
        var id=Guid.NewGuid();
        var session=Guid.NewGuid();
        var journal=new Journal(store,Role.Server);
        await journal.Record(session,new(id,"订单",repo,[new("main",null,tip,[],[])]),"就绪");
        var entry=journal.Read().Single();
        check(new[]{"修复","测试作者",tip[..10],session.ToString("N")}.All(q=>entry.Matches(q,"订单","main","准备","就绪",DateTime.Today))
            && !entry.Matches("","其他","","","",null) && !entry.Matches("","","","","",DateTime.Today.AddDays(1)),"offline filters");
        var old=entry with {Time=entry.Time.AddDays(-100),Id=Guid.NewGuid().ToString("N")};
        var oldFile=Path.Combine(server,"activity",old.Time.ToString("yyyy-MM"),session.ToString("N"),old.Id+".json");
        Store.Save(oldFile,old);
        var storage=new Storage(store);
        Inventory Scan(int days=90)=>storage.Scan(Role.Server,days);
        check(Scan(0).Candidates.Length==0 && Scan().Candidates.Length==1,"opt-in retention");
        var manifest=Path.Combine(server,"sessions",session.ToString("N"));
        Directory.CreateDirectory(Path.Combine(manifest,"sealed"));
        var folder=Directory.CreateDirectory(Path.Combine(root,"bundles")).FullName;
        var file=Path.Combine(folder,id.ToString("N")+".bundle");
        File.WriteAllText(file,"demo");
        var frozen=new Frozen(id,1,new(),4,Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))));
        var batch=new Batch(session,[frozen]);
        Store.Save(Path.Combine(manifest,"approval.json"),new Approval(batch,[],new()));
        Store.Save(Snapshots.Index(store),batch);
        check(Scan().Candidates.Length==0,"current protected");
        Store.Save(Snapshots.Index(store),new Batch(Guid.NewGuid(),[]));
        var candidates=Scan().Candidates;
        check(candidates.Length==2 && storage.Clean(Role.Server,90,candidates,()=>true)==0,"interrupt before deletion");
        var lockPath=Path.Combine(server,"interrupted.json");
        Store.Save(lockPath,"收件复核");
        check(Scan().Candidates.Length==0,"interrupted operation protected");
        File.Delete(lockPath);
        var transfer=Guid.NewGuid();
        var ticket=new Ticket(new(3,session,id,1,transfer,"main",tip,"main",tip,tip,4,frozen.Sha256),
            "订单",repo,"",repo,entry.Entries,[]);
        var ledger=Path.Combine(server,"deliveries.json");
        Store.Save(ledger,new Ledger([ticket],[new(transfer,Guid.NewGuid(),DateTimeOffset.Now,"待复核",null,0)]));
        check(Scan().Candidates.Length==0 && storage.Clean(Role.Server,90,candidates)==0,"new pending reference protected");
        Store.Save(ledger,new Ledger([],[]));
        File.WriteAllText(file,"user");
        check(storage.Clean(Role.Server,90,candidates)==1 && File.ReadAllText(file)=="user" && !File.Exists(oldFile)
            && journal.Read().Single().Id==entry.Id,"resume, changed file skipped");
        try {Storage.RequireSpace(root,long.MaxValue);throw new Exception();}
        catch(InvalidDataException e){check(e.Message.Contains("空间不足"),"reserve");}
        File.WriteAllText(file,"demo");
        check(storage.Clean(Role.Server,90,Scan().Candidates)==1 && !File.Exists(file),"sealed obsolete bundle removed");
        var many=entry with {Entries=Enumerable.Range(0,10000).Select(i=>entry.Entries[0] with {
            Oid=i.ToString("x40"),Message="历史提交-"+i}).ToArray()};
        Store.Save(Path.Combine(server,"activity","volume.json"),many);
        var loaded=journal.Read().Single(a=>a.Entries.Length==10000);
        check(loaded.Matches("历史提交-9999","","","","",null) && loaded.Entries.Chunk(50).Count()==200,"10000 metadata search and pages");
        File.WriteAllText(Path.Combine(server,"activity","broken.json"),"{");
        check(journal.Read().Any(a=>a.Name=="历史缺失"),"corrupt summary isolated");
        var demo=new DemoExchange(store);
        demo.Connect();
        new DemoExchange(store).Recover();
        check(demo.State==null,"reloaded recovery");
    }
}
