using GitBridge;

static class DeliveryTests
{
    public static async Task Run(string root,Action<bool,string> check)
    {
        var git = new GitRunner(true);
        var store = new Store(root);
        var upstream = Directory.CreateDirectory(Path.Combine(root,"公司.git")).FullName;
        var work = Directory.CreateDirectory(Path.Combine(root,"peer")).FullName;
        var dest = Directory.CreateDirectory(Path.Combine(root,"client-work")).FullName;
        Directory.CreateDirectory(store.Home(Role.Server));
        var repo = Path.Combine(dest,"project");
        Task<string> G(string path,params string[] args) => git.Run(path,default,args);
        Task<string> U(params string[] args) => G(upstream,args);
        Task<string> C(params string[] args) => G(repo,args);
        Task<string> P(params string[] args) => G(work,args);
        await U("init","--bare","-b","main");
        await P("init","-b","main");
        async Task<string> Commit(string dir,string label)
        {
            File.WriteAllText(Path.Combine(dir,label),label);
            await G(dir,"add",label);
            await G(dir,"commit","-m",label);
            return await G(dir,"rev-parse","HEAD");
        }
        var a = await Commit(work,"A");
        await P("branch","test");
        await Commit(work,"B");
        var c = await Commit(work,"C");
        await P("push",upstream,"main","test");
        var server = new ServerProjects(store);
        var remote = await server.Probe(upstream);
        var id = Guid.NewGuid();
        Project Config(string target) => new(id,upstream,"project",0,true,"main",
            [new("main",target,false),new("test",null,false)]);
        server.Save(remote,Config("test"));
        var client = new ClientProjects(store);
        var sync = new Snapshots(store);
        var delivery = new Delivery(store);
        var batch = await sync.Prepare();
        client.Save(dest,client.Discover(),[id]);
        await sync.Import(batch.Session);
        async Task<Offer?> Preview() => await delivery.Preview((await sync.Preview(batch.Session)).Single());
        check(await Preview()==null,"no local change");
        var d = await Commit(repo,"D");
        var cross = (await Preview())!;
        check(cross.Cross && cross.All.Length==3 && cross.Existing.Length==2,"cross 1 / 3 / 2");
        try { await delivery.Send(cross,false); throw new Exception("cross"); } catch (InvalidDataException) {}
        var sent = await delivery.Send(cross,true);
        check((await delivery.Send(cross,true)).Data==sent.Data,"duplicate");
        Console.WriteLine(string.Join("|",await delivery.Receive()));
        check(delivery.Book.Tasks.Length==1 && (await delivery.Receive()).Length==0,"receive once");
        var reviews = await delivery.ReviewAll();
        check(reviews.Single().Allowed,"ready");
        Console.WriteLine(string.Join("|",await delivery.Push(reviews)));
        check(await U("rev-parse","test")==d && await U("rev-parse","main")==c &&
            delivery.Book.Events.Sum(e=>e.Count)==3,"cross verified");
        server.Save(remote,Config("main"));
        async Task<Review> Next()
        {
            batch = await sync.Prepare();
            var offer = (await Preview())!;
            await delivery.Send(offer,false);
            Console.WriteLine(string.Join("|",await delivery.Receive()));
            return (await delivery.ReviewAll()).Single(r=>r.Allowed);
        }
        var next = await Next();
        var disconnected = new Delivery(store) { Checkpoint = (_,at)=>at=="after"?throw new IOException():Task.CompletedTask };
        await disconnected.Push([next]);
        var resumed = new Delivery(store);
        check(resumed.Book.Tasks.Single(t=>t.Id==next.Item.Id).Locked,"lost receipt");
        await resumed.ReviewAll();
        check(await U("rev-parse","main")==d && resumed.Book.Events.Sum(e=>e.Count)==3 &&
            resumed.Book.Tasks.Single(t=>t.Id==next.Item.Id).State==DeliveryState.Unattributed,"unknown no double count");
        var e = await Commit(repo,"E");
        var race = await Next();
        var changed = new Delivery(store) { Checkpoint=async (_,at)=>{if(at=="before") await U("update-ref","refs/heads/main",a,d);} };
        Console.WriteLine(string.Join("|",await changed.Push([race])));
        check(await U("rev-parse","main")==a,"rollback blocked on push connection");
        await U("update-ref","refs/heads/main",d,a);
        check(!delivery.Book.Tasks.Single(t=>t.Id==race.Item.Id).Locked,"guard failure identified");
        var deleted = new Delivery(store) { Checkpoint=async (_,at)=>{if(at=="before") await U("update-ref","-d","refs/heads/main",d);} };
        await deleted.Push([(await delivery.ReviewAll()).Single(r=>r.Allowed)]);
        check((await U("branch","--list","main"))=="","deleted target not recreated");
        await U("update-ref","refs/heads/main",d);
        var hooks=Path.Combine(upstream,"hooks");
        Directory.CreateDirectory(hooks);
        var guardFile=Path.Combine(hooks,"update");
        File.WriteAllText(guardFile,"#!/bin/sh\ngit update-ref refs/heads/main "+a+" "+d+"\nexit 0\n");
        var beforeUpdate = (await delivery.ReviewAll()).Single(r=>r.Allowed);
        await delivery.Push([beforeUpdate]);
        File.Delete(guardFile);
        check(await U("rev-parse","main")==a,"upstream old value checked during write");
        await U("update-ref","refs/heads/main",d,a);
        await P("fetch",upstream,"main");
        await P("switch","-c","peer","FETCH_HEAD");
        var f=await Commit(work,"F");
        await P("push",upstream,"peer:refs/heads/main");
        check(!(await delivery.ReviewAll()).Single().Allowed,"peer moved");
        await C("fetch",upstream,"main");
        await C("merge","--no-edit","FETCH_HEAD");
        var g=await C("rev-parse","HEAD");
        batch=await sync.Prepare();
        var merged=await delivery.Send((await Preview())!,false);
        Console.WriteLine(string.Join("|",await delivery.Receive()));
        var compare=await delivery.Compare(race.Item.Id,merged.Data.TransferId);
        check(compare.OnlyOld.Length==0 && compare.OnlyNew.Contains(g),"merged replacement");
        await delivery.Replace(compare,false);
        var restart = new Delivery(store);
        var surviving=(await restart.ReviewAll()).Single();
        check(surviving.Allowed && surviving.Item.Id==merged.Data.TransferId,"replacement restart");
        var colleague = new Delivery(store) { Checkpoint=async (_,at)=>{
            if(at!="after")return;
            await P("fetch",upstream,"main");
            await P("merge","--ff-only","FETCH_HEAD");
            await Commit(work,"H");
            await P("push",upstream,"peer:refs/heads/main");
        }};
        Console.WriteLine(string.Join("|",await colleague.Push([surviving])));
        check(await U("rev-parse","main")==await P("rev-parse","HEAD") && restart.Book.Events.Sum(x=>x.Count)==5,"later peer excluded");
        check(restart.Book.Tasks.Single(t=>t.Id==race.Item.Id).Related==merged.Data.TransferId,"replacement linked");
    }
}

