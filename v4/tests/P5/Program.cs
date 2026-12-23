using BridgeDesktop;
using static Bridge.Wire;
using System.Diagnostics;
var root=Path.GetFullPath("P5-lab");
string P(string path)=>Path.Combine(root,path);
Session Open(string role)=>new(P(role+"/profile"),false,role);
string Copy(string src,string role){
    var dest=P(role+"/"+Guid.NewGuid()+Path.GetExtension(src));
    File.Copy(src,dest);
    Check(Digest(src)==Digest(dest));
    Console.WriteLine($"{role} <- {new FileInfo(dest).Length} B {Digest(dest)}");
    return dest;
}
void Reject(Action act){
    try{act();}catch(InvalidDataException e){Console.WriteLine("拒绝 "+e.Message);return;}
    throw new Exception("accepted");
}
string Git(string repo,params string[] args){
    var psi=new ProcessStartInfo("git"){WorkingDirectory=repo,RedirectStandardOutput=true};
    foreach(var a in args)psi.ArgumentList.Add(a);
    using var proc=Process.Start(psi)!;
    var output=proc.StandardOutput.ReadToEnd().Trim();
    proc.WaitForExit();Check(proc.ExitCode==0);
    return output;
}
var bare=P("upstream.git");
var work=P("work");
const string b="p5-sync";
Check(Git(bare,"remote")==""&&Git(bare,"rev-parse",b)==Git(bare,"rev-parse","main"));
using(var d=Open("D"))
using(var l=Open("L")){
    Check(d.Fingerprint!=l.Fingerprint);
    Console.WriteLine(d.Fingerprint+" "+l.Fingerprint);
    if(!l.Ready){
        var invite=Copy(d.ExportCard(P("D")),"L");
        Reject(()=>l.ImportCard(invite,l.Fingerprint));
        l.ImportCard(invite,d.Fingerprint);
    }
    var reply=Copy(l.ExportCard(P("L")),"D");
    d.ImportCard(reply,l.Fingerprint);
    if(d.Config.Projects.Count==0)d.Add("git-bridge",bare,b,b);
    l.ImportCard(Copy(d.ExportCard(P("D")),"L"),d.Fingerprint);
}
using var desk=Open("D");
using var lap=Open("L");
var x=desk.Service;var y=lap.Service;
var id=desk.Config.Projects.Single().Id;
Check(lap.Config.Projects.Single().Id==id);
string Snapshot()=>Copy(x.Publish(x.Prepare(new(){{id,[b]}})!,Limit,true),"L");
var initial=Snapshot();
Console.WriteLine(y.Accept(initial));
Check(y.Accept(initial)=="duplicate");
if(!Directory.Exists(work))y.Checkout(id,work,b);
Check(Git(work,"rev-parse","HEAD")==Git(bare,"rev-parse",b));
File.WriteAllText(P("work/p5.txt"),"offline laptop");
Git(work,"add","p5.txt");
Git(work,"-c","user.name=P5","-c","user.email=p5@example.invalid","commit","-m","P5 laptop");
var delivery=Copy(y.Publish(y.Deliver(y.PreviewDelivery(id,b),true),Limit,true),"D");
Check(x.Accept(delivery)=="received"&&x.Accept(delivery)=="duplicate");
var task=x.ReadState().Tasks.Single().Key;
Console.WriteLine(x.Push(x.InspectTask(task),true));
Check(Git(work,"rev-parse","HEAD")==Git(bare,"rev-parse",b));
Console.WriteLine(Git(bare,"rev-parse",b));
Git(root,"clone","-b",b,bare,"desk-edit");
var edit=P("desk-edit");
File.AppendAllText(P("desk-edit/p5.txt")," + desktop");
Git(edit,"-c","user.name=P5","-c","user.email=p5@example.invalid","commit","-am","P5 desktop");
Git(edit,"push","origin",b);
x.Refresh(id,b);
Check(y.Accept(Snapshot())=="received");
y.Advance(y.Preview(id));
Check(Git(work,"rev-parse","HEAD")==Git(bare,"rev-parse",b)&&Git(work,"status","--porcelain")==""&&File.ReadAllText(P("work/p5.txt"))=="offline laptop + desktop");
Console.WriteLine("PASS "+Git(work,"rev-parse","HEAD"));
