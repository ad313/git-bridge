using static Git;
var root=Directory.CreateTempSubdirectory("GitBridge-V2-").FullName;
var batch=Guid.NewGuid().ToString("N");
var prefix="gitbridge-test/"+batch+"/";
var source=prefix+"source";
var target=prefix+"result";
var online=args.SequenceEqual(["--github"]);
var remote=online?"https://github.com/ad313/git-bridge.git":Path.Combine(root,"upstream.git");
var seed=Path.Combine(root,"seed");
var share=Path.Combine(root,"exchange");
var w=Path.Combine(root,"客户端 工作区");
var r=new Repo("test",remote,source,"",false,Path.Combine(root,"server.git"),w,Download:[source]);
Store.Home=root;
var c=new Config();
void Commit(string dir)=>Run(dir,"-c","user.name=Bridge Test","-c","user.email=test@example.invalid","commit","--allow-empty","-m","Synthetic round trip");
void Assert(bool ok,string title){if(!ok)throw new Exception(title);Console.WriteLine("PASS "+title);}
try{
    Console.WriteLine(prefix);
    Store.FileName=Path.Combine(root,"test-config.json");
    File.WriteAllText(Store.FileName,"{\"Account\":\"test\"}");
    Assert(Store.Read().Exchange==c.Exchange&&Store.Read().ServerIP==c.ServerIP,"incomplete settings use defaults");
    Native.VerifyNativeLayout();
    Console.WriteLine("PASS native IP Helper loopback read");
    var note=new Link(batch,true,Guid.NewGuid().ToString("B"),c.ServerIP,c.ClientIP,c.Share,"bridge",Environment.MachineName,
        System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value,true,"","","","Prepared");
    note.Save("Prepared");
    Assert(Link.Load()==note,"recovery record reload");
    note.Finish();
    Assert(!File.Exists(Link.FilePath),"cancel before adapter change");
    if(!online)Run("","init","--bare",remote);
    string Original()=>Run("","ls-remote","--heads",remote,"refs/heads/main");
    var original=Original();
    Assert(Run("","ls-remote","--heads",remote,"refs/heads/"+prefix+"*")=="","new namespace");
    Run("","init","-b",source,seed);Commit(seed);
    Run(seed,"push",remote,"HEAD:refs/heads/"+source);
    Directory.CreateDirectory(Path.Combine(share,"inbox"));
    Export(r,share);
    Assert(Run(Path.Combine(share,"test.git"),"for-each-ref","--format=%(refname)","refs/heads")=="refs/heads/server/"+source,"selected refs");
    Export(r with{ServerUrl="unavailable"},share,true);
    var exchange=Path.Combine(root,"catalog");
    var folder=Path.Combine(exchange,batch);
    Directory.CreateDirectory(folder);
    var advertised=r with{ServerUrl="https://example.org/test.git"};
    File.WriteAllText(Path.Combine(exchange,"test.active"),batch);
    File.WriteAllText(Path.Combine(folder,"ready"),advertised.ServerUrl);
    File.Copy(Path.Combine(share,"test.refs"),Path.Combine(folder,"test.refs"));
    var second=advertised with{Name="other",Hub=Path.Combine(root,"other.git"),LaptopWork=Path.Combine(root,"second")};
    var secondId=Guid.NewGuid().ToString("N");
    var other=Directory.CreateDirectory(Path.Combine(exchange,secondId)).FullName;
    File.WriteAllText(Path.Combine(exchange,"other.active"),secondId);
    File.WriteAllText(Path.Combine(other,"ready"),second.ServerUrl);
    File.Copy(Path.Combine(share,"test.refs"),Path.Combine(other,"other.refs"));
    Run("","clone","--bare",Path.Combine(share,"test.git"),Path.Combine(other,"other.git"));
    var server=c with{Projects=[advertised,second],Exchange=exchange};
    Directory.CreateDirectory(Path.Combine(folder,"inbox"));
    Run("","clone","--bare",Path.Combine(share,"test.git"),Path.Combine(folder,"test.git"));
    var stage=Path.Combine(root,"shared");
    Transfer.Stage(server,stage,[advertised,second]);
    ClientOnly=true;
    var cache=Path.Combine(root,"cache");
    var client=Transfer.Download(c,stage,cache);
    Assert(client.Projects.Length==2,"two-repository import");
    var item=Transfer.Read(stage).Items.Single(x=>x.Name=="test");
    var clientRepo=client.Projects.Single(x=>x.Name=="test");
    Refresh(client.Projects.Single(x=>x.Name=="other"),Path.Combine(cache,secondId));
    var cacheDir=Path.Combine(cache,batch);
    Refresh(clientRepo,cacheDir);
    Assert(Run(clientRepo.LaptopWork,"rev-parse","HEAD")==Run(seed,"rev-parse","HEAD"),"staged bundle offline checkout");
    Run(clientRepo.LaptopWork,"switch","-c",target);
    Commit(clientRepo.LaptopWork);
    Deliver(client,clientRepo,cacheDir,Preview(client,clientRepo));
    Transfer.Send(cache,stage,item);
    Transfer.Send(cache,stage,item);
    Transfer.Collect(stage,server);
    Transfer.Collect(stage,server);
    Assert(File.Exists(Path.Combine(folder,"inbox","test.bundle.ready")),"idempotent SMB staging and collection");
    ClientOnly=false;
    Catalog.Publish(c with{Projects=[advertised],Exchange=exchange});
    ClientOnly=true;
    var local=c with{Exchange=exchange};
    var json=File.ReadAllText(Catalog.PathFor(local));
    var imported=Catalog.Import(local,json);
    Assert(imported.Projects.Single().DefaultBranch==source&&!json.Contains("LaptopWork")&&!json.Contains("Hub"),"client auto catalog");
    try{Branches(advertised.ServerUrl,out _);throw new Exception("client network");}catch(Exception e)when(e.Message.Contains("禁止访问")){Console.WriteLine("PASS client offline");}
    Assert(Fetch(c,r,share).Ahead==0,"offline retry and first checkout");
    Run(w,"switch","-c",target);Commit(w);
    var id=Run(w,"rev-parse","HEAD");
    var p=Preview(c,r);
    Assert(p.Ahead==1&&p.Behind==0&&p.Target==target,"preview");
    var dirty=Path.Combine(w,"dirty.txt");
    File.WriteAllText(dirty,"keep");
    Refresh(r,share);
    Assert(File.ReadAllText(dirty)=="keep"&&Run(w,"rev-parse","HEAD")==id,"dirty work preserved");
    File.Delete(dirty);
    Console.WriteLine(Deliver(c,r,share,p));
    ClientOnly=false;
    var marker=Path.Combine(share,"inbox","test.bundle.ready");
    var good=File.ReadAllText(marker);
    File.AppendAllText(marker,"bad");
    try{Receive(c,r,share,batch);throw new Exception("accepted invalid receipt");}
    catch(Exception e)when(e.Message.Contains("交接文件校验失败")){Console.WriteLine("PASS tampering rejected");}
    File.WriteAllText(marker,good);
    var review=Receive(c,r,share,batch)!;
    Assert(review.Head==id&&review.Target==target&&review.RemoteId=="","review");
    Assert(Run("","ls-remote","--heads",remote,"refs/heads/"+target)=="","no push after receipt and review");
    if(!online){
        Run(seed,"push",remote,"HEAD:refs/heads/"+target);
        try{Upload(c,r,review,batch);throw new Exception("stale plan pushed");}
        catch(Exception e)when(e.Message.Contains("远端已变化")){Console.WriteLine("PASS stale plan rejected");}
        Run(remote,"update-ref","-d","refs/heads/"+target);
    }
    Upload(c,r,review,batch);
    Upload(c,r,review,batch);
    Assert(Run("","ls-remote","--heads",remote,"refs/heads/"+target).StartsWith(id+"\t"),"target "+id);
    Assert(Original()==original,"main unchanged");
    if(!online){
        Run(seed,"switch","-c",target);
        Run(seed,"-c","user.name=Remote","-c","user.email=test@example.invalid","commit","--allow-empty","-m","Concurrent upstream change");
        var theirs=Run(seed,"rev-parse","HEAD");
        Run(w,"fetch",seed,"refs/heads/"+target+":refs/remotes/bridge/"+target);
        var divergent=Preview(c,r);
        Assert(divergent.Ahead==1&&divergent.Behind==1,"divergence detected");
        try{Deliver(c,r,share,divergent);throw new Exception("divergence accepted");}
        catch(Exception e)when(e.Message.Contains("分叉")){}
        Assert(Run(w,"rev-parse","HEAD")==id&&Run(w,"rev-parse","refs/remotes/bridge/"+target)==theirs,"both tips preserved");
        File.WriteAllText(Path.Combine(w,"conflict.txt"),"local");Run(w,"add","conflict.txt");Commit(w);
        File.WriteAllText(Path.Combine(seed,"conflict.txt"),"remote");Run(seed,"add","conflict.txt");Commit(seed);
        Run(w,"fetch",seed,"refs/heads/"+target);
        try{Run(w,"-c","user.name=Test","-c","user.email=test@example.invalid","merge","FETCH_HEAD");}catch(Git.GitFailure){}
        try{Inspect(r);throw new Exception("conflict missed");}catch(Exception e)when(e.Message.Contains("文件冲突")){Console.WriteLine("PASS unresolved file conflict warning");}
    }
    Console.WriteLine("NIC count "+Store.Nics().Length);
}finally{
    if(Path.GetDirectoryName(root)==Path.TrimEndingDirectorySeparator(Path.GetTempPath())&&Path.GetFileName(root).StartsWith("GitBridge-V2-")){
        foreach(var f in Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories))File.SetAttributes(f,FileAttributes.Normal);
        Directory.Delete(root,true);
        Console.WriteLine("cleaned="+!Directory.Exists(root));
    }
}
