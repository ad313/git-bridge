using Bridge;
using System.Diagnostics;
using System.Security.Cryptography;
using static Bridge.Wire;

var temp=Directory.CreateTempSubdirectory("BridgeP3-");
string P(string name)=>Path.Combine(temp.FullName,name);
string Git(string repo,params string[] cmd){
    var psi=new ProcessStartInfo("git"){WorkingDirectory=repo,RedirectStandardOutput=true,RedirectStandardError=true};
    foreach(var k in psi.Environment.Keys.Where(k=>k.StartsWith("GIT_")).ToArray()) psi.Environment.Remove(k);
    psi.Environment["GIT_CONFIG_NOSYSTEM"]="1";psi.Environment["GIT_CONFIG_GLOBAL"]="NUL";
    foreach(var x in new[]{"-c","user.name=Lab","-c","user.email=lab@example.invalid","-c","core.autocrlf=false"}.Concat(cmd)) psi.ArgumentList.Add(x);
    using var proc=Process.Start(psi)!;
    var output=proc.StandardOutput.ReadToEnd(); var error=proc.StandardError.ReadToEnd();
    proc.WaitForExit();Check(proc.ExitCode==0,error);return output.Trim();
}
string Commit(string repo,string file){
    File.WriteAllBytes(Path.Combine(repo,file),RandomNumberGenerator.GetBytes(1024));
    Git(repo,"add","--",file);
    Git(repo,"commit","-qm",file);
    return Git(repo,"rev-parse","HEAD");
}
void Reject(Action act,string label){
    try{act();}catch(InvalidDataException){Console.WriteLine("BLOCK "+label);return;}
    throw new Exception("Not blocked "+label);
}
using var kd=RSA.Create(2048);using var kl=RSA.Create(2048);
var pair=Guid.NewGuid();var p=Guid.NewGuid();
var desktop=new Link(pair,"D",kd,kl);var laptop=new Link(pair,"L",kl,kd);
var config=new Rule(p,1,["dev","test","main"],[new("dev","dev"),new("dev","test"),new("dev","main")]);
string src=P("上游工作区"),up=P("company.git"),work=P("笔记本");
string Tip(string branch)=>Git(up,"rev-parse","refs/heads/"+branch);
Action<string>? fault=null;
Exchange Desk()=>new(P("desktop"),desktop,[config],k=>fault?.Invoke(k));
try{
    Directory.CreateDirectory(src);
    Git(src,"init","-q","--template=","-b","dev");
    var seed=Commit(src,"初始.bin");
    Git(src,"branch","test");Git(src,"branch","main");
    Git(src,"clone","--bare","--no-local",src,up);
    using var l=new Exchange(P("laptop"),laptop,[config]);
    using var d=Desk();
    d.Bind(p,up,true);
    d.Refresh(p,"dev","test","main");
    string Snapshot(params string[] names){
        var draft=d.Prepare(new(){{p,names}})!;
        return d.Publish(draft,Limit,true);
    }
    var initial=Snapshot("dev","test","main");
    Check(l.Accept(initial)=="received");
    Reject(()=>l.Checkout(p,src,"dev"),"non-empty");
    if(args.Contains("limits")){
        var path=P("旧库");
        Directory.CreateDirectory(path);
        Git(path,"init","-q","--template=","-b","dev");
        var unrelated=Commit(path,"other.bin");
        Reject(()=>l.Bind(p,path,false),"unconfirmed");
        Reject(()=>l.Bind(p,path,true),"unrelated");
        var shallow=Path.Combine(path,".git/shallow");
        File.WriteAllText(shallow,unrelated+"\n");
        Reject(()=>l.Bind(p,path,true),"shallow");
        File.Delete(shallow);
        var attrs=Path.Combine(path,".gitattributes");
        File.WriteAllText(attrs,"*.abc filter=lfs diff=lfs merge=lfs -text\n");
        Git(path,"add",".gitattributes");Git(path,"commit","-qm","LFS");
        using var fresh=new Exchange(P("limits"),laptop,[config]);
        Reject(()=>fresh.Bind(p,path,true),"LFS");
        Git(path,"update-index","--add","--cacheinfo","160000",unrelated,"sub");
        Git(path,"commit","-qm","submodule");
        Reject(()=>fresh.Bind(p,path,true),"submodule");
        Check(!fresh.ReadState().Bindings.ContainsKey(p));
        var elsewhere=P("second.git");
        Git(src,"clone","--bare","--no-local",src,elsewhere);
        Reject(()=>d.Bind(p,elsewhere,true),"different upstream");
        var another=Guid.NewGuid();
        using(var renamed=new Exchange(P("renamed"),desktop,[config,config with{Project=another}])){
            renamed.Bind(p,up,true);
            renamed.Bind(another,elsewhere,true);
            Check(renamed.ReadState().Bindings.Count==2);
        }
        var empty=P("空目录");
        Directory.CreateDirectory(empty);
        l.Checkout(p,empty,"dev");
        Git(src,"mv","初始.bin","temp.bin");
        Git(src,"mv","temp.bin","初始.BIN");
        Git(src,"commit","-qm","case only");
        Git(src,"push","-q",up,"dev");
        d.Refresh(p,"dev");
        l.Accept(Snapshot("dev"));
        Reject(()=>l.Preview(p),"tracked case rename");
        Check(Git(empty,"rev-parse","HEAD")==seed);
        Console.WriteLine("PASS limits");
        return;
    }
    l.Checkout(p,work,"dev");
    Check(Git(work,"rev-parse","HEAD")==seed);
    string Return(string target="dev"){
        var hand=l.PreviewDelivery(p,target);
        if(target!="dev") Reject(()=>l.Deliver(hand,true),"cross export confirmation");
        var draft=l.Deliver(hand,true,true);
        Check(!draft.Full);
        var file=l.Publish(draft,Limit);
        Check(d.Accept(file)=="received");
        Console.WriteLine("handoff bytes "+draft.Size);
        return file;
    }
    Transfer Latest()=>d.ReadState().Tasks.Values.Last(t=>t.Status=="pending");
    void Results(){
        var draft=d.Prepare([])!;
        Check(draft.Size<16384);
        Check(l.Accept(d.Publish(draft,Limit))=="control");
        Console.WriteLine("receipt bytes "+draft.Size);
    }
    if(args.Contains("work")){
    var originalConfig=Digest(Path.Combine(work,".git/config"));
    var newTip=Commit(src,"new.bin");
    Git(src,"push","-q",up,"dev"); d.Refresh(p,"dev");
    Check(l.Accept(Snapshot("dev"))=="received");
    Check(Git(work,"rev-parse","HEAD")==seed);
    var plan=l.Preview(p);
    Check(plan.Behind==1&&plan.Ahead==0);
    var ignored=Path.Combine(work,".git/info/exclude");
    Directory.CreateDirectory(Path.GetDirectoryName(ignored)!);
    File.WriteAllText(ignored,"new.bin\n");
    var collision=Path.Combine(work,"new.bin");
    File.WriteAllText(collision,"local");
    Reject(()=>l.Advance(plan),"ignored collision");
    Check(File.ReadAllText(collision)=="local");
    File.Delete(collision);
    File.WriteAllText(ignored,"");
    File.WriteAllText(Path.Combine(work,"NEW.bin"),"mine");
    Reject(()=>l.Advance(plan),"case mismatch untracked");
    File.Delete(Path.Combine(work,"NEW.bin"));
    Git(work,"switch","-q","--detach");
    Reject(()=>l.Advance(plan),"detached");
    Git(work,"switch","-q","dev");
    var marker=Path.Combine(work,".git/MERGE_HEAD");
    File.WriteAllText(marker,seed);
    Reject(()=>l.Advance(plan),"busy");
    File.Delete(marker);
    var tracked=Path.Combine(work,"初始.bin");
    var bytes=File.ReadAllBytes(tracked);
    File.WriteAllText(tracked,"changed");
    Reject(()=>l.Advance(plan),"modified");
    Git(work,"add","--","初始.bin");
    var idx=Digest(Path.Combine(work,".git/index"));
    Reject(()=>l.Advance(plan),"staged");
    Check(idx==Digest(Path.Combine(work,".git/index"))&&File.ReadAllText(tracked)=="changed");
    File.WriteAllBytes(tracked,bytes);
    Git(work,"add","--","初始.bin");
    l.Advance(l.Preview(p));
    Check(Git(work,"rev-parse","HEAD")==newTip && Digest(Path.Combine(work,".git/config"))==originalConfig);
    Console.WriteLine("PASS safe fast forward");
    var mine=Commit(work,"mine.bin");
    Commit(src,"theirs.bin");
    Git(src,"push","-q",up,"dev");d.Refresh(p,"dev");
    l.Accept(Snapshot("dev"));
    var split=l.Preview(p);
    Check(split.Ahead==1&&split.Behind==1);
    Reject(()=>l.Advance(split),"divergent");
    Reject(()=>l.PreviewDelivery(p,"dev"),"divergent handoff");
    Check(Git(work,"rev-parse","HEAD")==mine);
    using var old=new Exchange(P("old"),laptop,[config]);
    old.Accept(initial);
    var local=Path.Combine(work,"local.bin");
    File.WriteAllText(local,"keep");
    Git(work,"remote","add","origin",up);
    var cfg=Digest(Path.Combine(work,".git/config"));
    old.Bind(p,work,true);
    Check(File.ReadAllText(local)=="keep" && Digest(Path.Combine(work,".git/config"))==cfg && Git(work,"rev-parse","HEAD")==mine);
    Reject(()=>d.Bind(p,up,true),"replacement upstream");
    Console.WriteLine("PASS dirty existing binding, divergence");

        return;
    }
    if(args.Contains("race")){
    Commit(work,"previous.bin");
    Return();
    var prior=Latest();
    var next=Commit(work,"next.bin");
    Return();
    var latest=Latest();
    d.Cancel(prior.Id,"new snapshot",latest.Id);
    Check(d.ReadState().Tasks[prior.Id].Status=="replaced" && d.ReadState().Tasks[latest.Id].Replaces==prior.Id);
    Reject(()=>d.InspectTask(prior.Id),"replaced");
    var check=d.InspectTask(latest.Id);
    Git(up,"update-ref","-d","refs/heads/dev",seed);
    Reject(()=>d.Push(check,true),"deleted");
    Git(up,"update-ref","refs/heads/dev",seed);
    var colleague=Commit(src,"colleague.bin");
    Git(src,"push","-q",up,"dev");
    Reject(()=>d.Push(check,true),"concurrent change");
    Check(Tip("dev")==colleague);
    Git(up,"update-ref","refs/heads/dev",seed,colleague);
    fault=k=>{if(k=="before-write") Git(up,"update-ref","refs/heads/dev",colleague,seed);};
    Reject(()=>d.Push(check,true),"atomic race");
    Check(Tip("dev")==colleague && d.Resolve(latest.Id)=="changed");
    fault=null;
    // Existing upstream already contains the next handoff.
    Git(up,"update-ref","refs/heads/dev",seed,colleague);
    var tip=Commit(work,"already.bin");
    Return();
    var included=Latest();
    Git(work,"push","-q",up,"dev");
    Check(d.InspectTask(included.Id).Status=="included"&&Tip("dev")==tip);
    Console.WriteLine("PASS replacement, deletion, concurrency, already included");

        return;
    }
    Reject(()=>l.PreviewDelivery(p,"dev"),"no local changes");
    var first=Commit(work,"第一笔.bin");
    Reject(()=>l.PreviewDelivery(p,"main"),"protected");
    var firstPackage=Return();
    var t=Latest();
    Check(d.Accept(firstPackage)=="duplicate"&&d.ReadState().Tasks.Count==1);
    if(args.Contains("policy")){
        d.Dispose();
        using(var ro=new Exchange(P("desktop"),desktop,[config with{Writes=null}]))
            Reject(()=>ro.InspectTask(t.Id),"changed to read-only");
        using(var revised=new Exchange(P("desktop"),desktop,[config with{Revision=2}]))
            Reject(()=>revised.InspectTask(t.Id),"revision changed");
        using(var resumed=Desk()){
            l.NewGeneration();
            l.Advertise(p,"dev");
            Check(resumed.Accept(l.Publish(l.Prepare([])!,Limit))=="control");
            Check(resumed.ReadState().Tasks[t.Id].Status=="retired");
            Reject(()=>resumed.InspectTask(t.Id),"retired");
            Check(Tip("dev")==seed);
            var forged=Read(firstPackage,desktop);
            var stage=P("forged");
            Read(firstPackage,desktop,stage);
            var item=forged.Items.Single();
            var changed=item.Heads.Single() with{Target="main"};
            var f=P("forged.gbx");
            Write(f,forged with{Package=Guid.NewGuid(),Generation=2,Sequence=200,Items=[item with{Heads=[changed]}]},kl,stage);
            Reject(()=>resumed.Accept(f),"signed protected destination");
            Check(Tip("main")==seed&&resumed.ReadState().Tasks.Count==1);
        }
        Console.WriteLine("PASS policy and epoch");
        return;
    }
    var review=d.InspectTask(t.Id);
    Check(review.Local.Length==1&&review.Scope.Length==1);
    Reject(()=>d.Push(review with{Scope=[]},true),"edited scope");
    Check(d.Push(review,true)=="pushed"&&Tip("dev")==first);
    Results();
    Check(l.ReadState().Results.Values.Any(a=>a.Kind=="pushed"&&a.Package==t.Package));
    d.Refresh(p,"dev");
    Check(d.Prepare(new(){{p,["dev"]}})==null,"unexpected resend");
    Console.WriteLine("PASS same branch, exact result and no resend");
    var two=Commit(work,"second.bin");
    Return("test");
    var cross=Latest();
    var range=d.InspectTask(cross.Id);
    Check(range.Local.Length==1&&range.Scope.Length==2);
    Reject(()=>d.Push(range,true),"cross write confirmation");
    fault=k=>{if(k=="lost-response") throw new IOException("disconnect");};
    try{d.Push(range,true,true);throw new Exception();}catch(IOException){}
    fault=null;
    Check(Tip("test")==two && d.ReadState().Tasks[cross.Id].Status=="unknown");
    Reject(()=>d.Push(range,true,true),"unknown retry");
    Reject(()=>d.Cancel(cross.Id,"skip"),"unknown cancel");
    d.Dispose();
    using(var reopened=Desk()){
        Check(reopened.Resolve(cross.Id)=="included");
        Check(reopened.ReadState().Tasks[cross.Id].Status=="included");
        var reply=reopened.Publish(reopened.Prepare([])!,Limit);
        Check(l.Accept(reply)=="control");
        Check(l.ReadState().Tips[p.ToString("N")+"/test"]==two);
        Console.WriteLine("PASS cross and restart after lost response");
    }
 }finally{
    foreach(var f in temp.EnumerateFiles("*",SearchOption.AllDirectories)) f.Attributes=FileAttributes.Normal;
    temp.Delete(true);
    Check(!Directory.Exists(temp.FullName));
}
