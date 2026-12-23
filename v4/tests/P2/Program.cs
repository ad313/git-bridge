using Bridge;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using static Bridge.Wire;

var tmp=Directory.CreateTempSubdirectory("BridgeP2-");
var root=tmp.FullName;
using var a=RSA.Create(2048);
using var b=RSA.Create(2048);
Guid pair=Guid.NewGuid(),x=Guid.NewGuid(),y=Guid.NewGuid();
var d=new Link(pair,"D",a,b);
var l=new Link(pair,"L",b,a);
Rule[] rules=[new(x,1,["main","side"]),new(y,1,["main","side"])];
string Home(string name)=>Path.Combine(root,name);
Exchange Open(string name,Link link,string? crash=null)=>new(Home(name),link,rules,k=>{
    if(k==crash) throw new IOException("injected "+k);
});
void Reject(Action test){
    try{test();}
    catch(Exception e) when(e is InvalidDataException or IOException or JsonException or ArgumentException or CryptographicException){return;}
    throw new Exception("Expected rejection");
}
string Git(string dir,params string[] args){
    var info=new ProcessStartInfo("git"){WorkingDirectory=dir,RedirectStandardOutput=true,RedirectStandardError=true};
    foreach(var arg in args) info.ArgumentList.Add(arg);
    using var p=Process.Start(info)!;
    var output=p.StandardOutput.ReadToEnd();
    var err=p.StandardError.ReadToEnd();
    p.WaitForExit();Check(p.ExitCode==0,err);
    return output.Trim();
}
var source=Home("工作区");Directory.CreateDirectory(source);
void Commit(string name,int size=1024){
    File.WriteAllBytes(Path.Combine(source,name),RandomNumberGenerator.GetBytes(size));
    Git(source,"add","--",name);
    Git(source,"-c","user.name=lab","-c","user.email=test@example.invalid","-c","commit.gpgsign=false","commit","-qm",name);
}
void Push(Exchange node,Guid project,string branch="main")=>Git(source,"push","-q",node.Cache(project),branch);
Dictionary<Guid,string[]> one=new(){{x,["main"]}};
try{
    Git(source,"init","-q","--template=","-b","main");
    Commit("seed.bin",32<<20);
    Git(source,"branch","base");
    string initial;
    using(var desk=Open("d",d)){
        Push(desk,x);
        var draft=desk.Prepare(one)!;
        Check(draft.Full);
        Reject(()=>desk.Publish(draft,Limit));
        Reject(()=>desk.Publish(draft,1,true));
        Check(!File.Exists(desk.Published(draft.Id)));
        initial=desk.Publish(draft,Limit,true);
        Console.WriteLine("full "+draft.Size);
    }
    using(var lap=Open("l",l)){
        Check(lap.Accept(initial)=="received");
        Check(lap.Accept(initial)=="duplicate");
        Check(lap.ReadState().Queue.Count==1);
        var receipt=lap.Prepare([])!;
        Check(receipt.Size<16384);
        var path=lap.Publish(receipt,Limit);
        using var desk=Open("d",d);
        Check(desk.Accept(path)=="control");
        Check(desk.Prepare(one)==null);
        Console.WriteLine("receipt "+receipt.Size);
    }
    Commit("新增.bin");
    string delta;
    using(var desk=Open("d",d)){
        Push(desk,x);
        var draft=desk.Prepare(one)!;
        Check(!draft.Full && draft.Size<327680);
        delta=desk.Publish(draft,Limit);
        Console.WriteLine("delta "+draft.Size);
    }
    using(var lap=Open("l",l)){
        Check(lap.Accept(delta)=="received");
        Check(lap.ReadState().Tips.Values.Single()==Git(source,"rev-parse","main"));
    }
    Console.WriteLine("PASS basic");
    // Return a real increment, piggybacking the earlier receipt.
    using(var lap=Open("l",l))
    using(var desk=Open("d",d)){
        Commit("return.bin");Push(lap,x);
        var draft=lap.Prepare(one)!;
        Check(!draft.Full && draft.Size<327680);
        var file=lap.Publish(draft,Limit);
        Check(desk.Accept(file)=="received");
        Check(desk.ReadState().Queue.Count==1);
        desk.Resend(Read(delta,d,own:true).Package);
        Check(desk.ReadState().Queue.Count==1);
        Console.WriteLine("return "+draft.Size);
    }
    // A second independent history keeps fault tests small.
    Git(source,"switch","-q","--orphan","small");
    Commit("tiny.bin");
    Git(source,"branch","-M","main");
    Dictionary<Guid,string[]> small=new(){{y,["main"]}};
    string basic;
    using(var host=Open("small",d)){
        Push(host,y);
        basic=host.Publish(host.Prepare(small)!,Limit,true);
    }
    var original=Read(basic,l);
    string Alter(string kind){
        var path=Home(kind+".gbx");
        File.Copy(basic,path);
        using var z=ZipFile.Open(path,ZipArchiveMode.Update);
        var entry=z.GetEntry("manifest.json")!;
        using var buf=new MemoryStream();
        using(var src=entry.Open()) src.CopyTo(buf);
        var json=Encoding.UTF8.GetString(buf.ToArray());
        void Add(string name,byte[] bytes){
            using var stream=z.CreateEntry(name).Open();stream.Write(bytes);
        }
        void Sign(string text){
            var raw=Encoding.UTF8.GetBytes(text);
            entry.Delete();z.GetEntry("manifest.sig")!.Delete();
            Add("manifest.json",raw);
            Add("manifest.sig",a.SignData(raw,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1));
        }
        switch(kind){
            case "duplicate-key":Sign("{\"Schema\":1,"+json[1..]);break;
            case "repeat-path":Add("manifest.sig",[1]);break;
            case "parent":Add("../escape",[1]);break;
            case "bad-sign":z.GetEntry("manifest.sig")!.Delete();Add("manifest.sig",[1]);break;
            case "limit":entry.Delete();Add("manifest.json",new byte[1048577]);break;
            case "digest":Sign(json.Replace(original.Items[0].Hash,new string('A',64)));break;
            case "revision":Sign(json.Replace("\"Revision\":1","\"Revision\":2"));break;
            case "extra-ref":Sign(json.Replace("\"Branch\":\"main\"","\"Branch\":\"side\""));break;
            case "collision":Sign(json+" ");break;
        }
        return path;
    }
    using(var node=Open("invalid",l)){
        foreach(var kind in new[]{"duplicate-key","repeat-path","parent","bad-sign","limit","digest","revision","extra-ref"}){
            var file=Alter(kind);
            Reject(()=>node.Accept(file));
            Check(node.ReadState().Received.Count==0 && node.ReadState().Pending==null);
        }
        Reject(()=>Read(basic,l with{Pair=Guid.NewGuid()}));
        Reject(()=>Read(basic,d));
        var cut=Home("cut.gbx");File.WriteAllBytes(cut,File.ReadAllBytes(basic)[..100]);
        Reject(()=>node.Accept(cut));
        node.Accept(basic);
        var collision=Alter("collision");
        Reject(()=>node.Accept(collision));
        Check(node.ReadState().Received.Count==1);
    }
    Console.WriteLine("PASS malformed, pair, rules, digest, collision");
    foreach(var point in new[]{"copy","in-file","state-write","in-intent","objects","pin","before-commit","in-done"}){
        using(var clean=Open(point,l)){}
        using(var node=Open(point,l,point)){
            try{node.Accept(basic);throw new Exception("not injected");}
            catch(IOException e) when(e.Message=="injected "+point){}
        }
        using var recovered=Open(point,l);
        if(point is "copy" or "in-file" or "state-write") recovered.Accept(basic);
        Check(recovered.ReadState().Queue.Count==1 && recovered.Accept(basic)=="duplicate");
        Check(recovered.ReadState().Tips.Values.Single()==original.Items[0].Heads[0].Tip);
        Console.WriteLine("PASS "+point);
    }
    foreach(var point in new[]{"draft","out-intent","out-file","out-done"}){
        using(var clean=Open(point,l)) clean.Accept(basic);
        using(var node=Open(point,l,point)){
            try{node.Publish(node.Prepare([])!,Limit);throw new Exception("not injected");}
            catch(IOException e) when(e.Message=="injected "+point){}
        }
        using var recovered=Open(point,l);
        if(point=="draft") recovered.Publish(recovered.Prepare([])!,Limit);
        Check(recovered.ReadState().Queue.Count==0);
        recovered.Resend(recovered.ReadState().Sent.Keys.Single());
        Console.WriteLine("PASS "+point);
    }
    using(var desk=Open("pagesD",d))
    using(var lap=Open("pagesL",l)){
        Git(source,"branch","side");
        Commit("desktop.bin");
        Push(desk,y);
        Git(source,"switch","-q","side");
        for(int i=0;i<18;i++) Git(source,"-c","user.name=lab","-c","user.email=test@example.invalid","-c","commit.gpgsign=false","commit","--allow-empty","-qm","page");
        Git(source,"push","-q",lap.Cache(y),"side:main");
        lap.Advertise(y,"main");
        string Send(Exchange u,Exchange v){
            var f=u.Publish(u.Prepare([])!,Limit);
            Check(v.Accept(f)=="control");
            return f;
        }
        var first=Send(lap,desk);
        Check(desk.ReadState().Queue.Single().Kind=="next");
        Send(desk,lap);
        Send(lap,desk);
        var data=desk.Prepare(small)!;
        Check(!data.Full);
        var file=desk.Publish(data,Limit);
        Check(lap.Accept(file)=="received");
        lap.NewGeneration();
        lap.Advertise(y,"main");
        Send(lap,desk);
        var old=Home("old-gen.gbx");
        var oldM=Read(first,d);
        Write(old,oldM with{Package=Guid.NewGuid()},b,root);
        Reject(()=>desk.Accept(old));
        Console.WriteLine("PASS page 2 and retired generation");
    }
    using(var desk=Open("orderD",d))
    using(var lap=Open("orderL",l)){
        Push(desk,y,"side");
        var side=desk.Publish(desk.Prepare(new(){{y,["side"]}})!,Limit,true);
        Git(source,"switch","-q","main");Push(desk,y);
        var main=desk.Publish(desk.Prepare(small)!,Limit,true);
        Check(lap.Accept(main)=="received" && lap.Accept(side)=="received");
        Check(lap.ReadState().Tips.Count==2);
        Console.WriteLine("PASS independent branch ordering");
    }
    using(var desk=Open("d",d))
    using(var lap=Open("partial",l)){
        Push(desk,y);
        using(var before=Open("before-loss",l)){
            Git(source,"push","-q",before.Cache(x),"base:main");
            before.Advertise(x,"main");
            // Match the active pair's sequence using fresh, independently confirmed declarations.
            for(int r=0;r<4;r++){
                before.Advertise(x,"main");
                desk.Accept(before.Publish(before.Prepare([])!,Limit));
            }
        }
        lap.NewGeneration();
        var pack=desk.Prepare(new(){{x,["main"]},{y,["main"]}})!;
        var path=desk.Publish(pack,Limit,true);
        var result=lap.Accept(path);
        Check(result=="missing,received",result);
        var req=lap.Publish(lap.Prepare([])!,Limit);
        Check(desk.Accept(req)=="control");
        var repair=desk.Prepare(new(){{x,["main"]},{y,["main"]}})!;
        Check(repair.Full);
        Reject(()=>desk.Publish(repair,Limit));
        Console.WriteLine("PASS missing prerequisite, independent project, full stop");
    }
    using(var low=new Exchange(Home("low"),l,rules,freeBytes:()=>0)){
        Reject(()=>low.Accept(basic));
        Reject(()=>low.Prepare(small));
        Check(low.ReadState().Received.Count==0);
    }
    Console.WriteLine("PASS capacity guard");
    Console.WriteLine("PASS P2");
}finally{
    foreach(var f in tmp.EnumerateFiles("*",SearchOption.AllDirectories)) f.Attributes=FileAttributes.Normal;
    tmp.Delete(true);
    Check(!Directory.Exists(root));
}
