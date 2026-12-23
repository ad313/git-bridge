using GitBridge;
using System.Security.Cryptography;
using System.Text.Json;

static class ReceiptTests
{
    public static async Task Run(string root,Action<bool,string> check)
    {
        var git=new GitRunner(true);
        var store=new Store(root);
        var server=new ServerProjects(store);
        var folder=Directory.CreateDirectory(store.Home(Role.Server)).FullName;
        var work=Directory.CreateDirectory(Path.Combine(root,"work")).FullName;
        Task<string> G(params string[] args)=>git.Run(work,default,args);
        await G("init","-b","dev");
        await G("commit","--allow-empty","-m","base");
        var baseline=await G("rev-parse","HEAD");
        await G("commit","--allow-empty","-m","离线提交");
        var tip=await G("rev-parse","HEAD");
        var bundle=Path.Combine(root,"transfer.bundle");
        await G("bundle","create",bundle,"refs/heads/dev","^"+baseline);
        var bytes=File.ReadAllBytes(bundle);
        string Hash(byte[] value)=>Convert.ToHexString(SHA256.HashData(value));
        var projects=new List<Project>();
        var session=Guid.NewGuid();
        var items=new List<Frozen>();
        foreach(var name in new[]{"缺标记","保护","错误摘要","额外文件","一","二","三","四"})
        {
            var source=Directory.CreateDirectory(Path.Combine(root,name+".git")).FullName;
            var id=Guid.NewGuid();
            var p=new Project(id,source,name,1,true,"dev",[new("dev","dev",false),new("main",null,true)]);
            projects.Add(p);
            items.Add(new Frozen(id,1,new(){{"dev",baseline},{"main",baseline}},0,""));
            if(name is not ("一" or "二" or "三" or "四")) continue;
            await git.Run(source,default,"init","--bare","-b","dev");
            await G("push",source,baseline+":refs/heads/dev");
            var cache=Directory.CreateDirectory(Path.Combine(folder,"history",id.ToString("N"))).FullName;
            await git.Run(cache,default,"init","--bare");
            await G("push",cache,baseline+":refs/snapshots/"+baseline);
        }
        server.Write(projects.ToArray());
        Delivery.Authorize(store,new(session,items.ToArray()),projects.ToArray());
        foreach(var p in projects)
        {
            var transfer=Guid.NewGuid();
            var dir=Directory.CreateDirectory(Path.Combine(root,"inbox",session.ToString("N"),p.Id.ToString("N"),transfer.ToString("N"))).FullName;
            var m=new Manifest(3,session,p.Id,1,transfer,"dev",baseline,p.Name=="保护"?"main":"dev",baseline,tip,bytes.Length,
                p.Name=="错误摘要"?"bad":Hash(bytes));
            var json=JsonSerializer.SerializeToUtf8Bytes(m,JsonSerializerOptions.Web);
            File.Copy(bundle,Path.Combine(dir,"changes.bundle"));
            File.WriteAllBytes(Path.Combine(dir,"manifest.json"),json);
            if(p.Name!="缺标记") File.WriteAllText(Path.Combine(dir,"READY"),Hash(json));
            if(p.Name=="额外文件") File.WriteAllText(Path.Combine(dir,"more"),"extra");
        }
        var d=new Delivery(store);
        var messages=await d.Receive();
        Console.WriteLine(string.Join(" | ",messages));
        check(messages.Count(m=>m.StartsWith("已隔离"))==4 && d.Book.Tasks.Length==4,"quarantine + independent acceptance");
        var reviews=await d.ReviewAll();
        var one=reviews.Single(r=>r.Item.Name=="一");
        var two=reviews.Single(r=>r.Item.Name=="二");
        await d.Push([one]);
        check(await git.Run(one.Item.Source,default,"rev-parse","dev")==tip &&
            await git.Run(two.Item.Source,default,"rev-parse","dev")==baseline,"only selected group pushed");
        var path=Path.Combine(folder,"sessions",session.ToString("N"),"sealed",one.Item.Data.RepoId.ToString("N"),one.Item.Id.ToString("N"));
        var json2=JsonSerializer.SerializeToUtf8Bytes(one.Item.Data with {TipOid=baseline},JsonSerializerOptions.Web);
        File.WriteAllBytes(Path.Combine(path,"manifest.json"),json2);
        File.WriteAllText(Path.Combine(path,"READY"),Hash(json2));
        check((await d.Receive()).Any(m=>m.Contains("同号")),"conflicting replay rejected");
        server.Write(projects.Select(p=>p.Name=="二" ? p with {Enabled=false} : p).ToArray());
        await d.Push([two]);
        check(await git.Run(two.Item.Source,default,"rev-parse","dev")==baseline,"disabled after approval");
        var three=reviews.Single(r=>r.Item.Name=="三");
        var four=reviews.Single(r=>r.Item.Name=="四");
        var race=new Delivery(store){Checkpoint=async (item,at)=>{
            if(at=="before") await G("push",item.Source,tip+":refs/heads/dev");
        }};
        Console.WriteLine(string.Join("|",await race.Push([three])));
        check(d.Book.Tasks.Single(t=>t.Id==three.Item.Id).State==DeliveryState.Unchanged,"peer pushed identical after confirmation");
        await G("push",four.Item.Source,tip+":refs/heads/dev");
        await d.ReviewAll();
        check(d.Book.Tasks.Single(t=>t.Id==four.Item.Id).State==DeliveryState.Included && d.Book.Events.Sum(e=>e.Count)==1,
            "already contained not counted");
        d.Cancel(two.Item.Id);
        check(new Delivery(store).Book.Tasks.All(t=>!t.Open),"cancel persisted");
    }
}

