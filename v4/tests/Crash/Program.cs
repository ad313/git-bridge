using Bridge;
using System.Diagnostics;
using System.Security.Cryptography;
using static Bridge.Wire;

using var signer=RSA.Create(2048);
using var trusted=RSA.Create(2048);
var pair=Guid.Parse("dceb35f3-7d52-4f10-8993-70b0d0ed9030");
var project=Guid.Parse("317b822c-ff04-4b1f-9942-5f9ea9d2ab04");
Rule[] rules=[new(project,1,["main"])];
var link=new Link(pair,"L",signer,trusted);
if(args.Length==3){
    signer.ImportPkcs8PrivateKey(Convert.FromBase64String(Console.ReadLine()!),out _);
    trusted.ImportSubjectPublicKeyInfo(Convert.FromBase64String(Console.ReadLine()!),out _);
    using var node=new Exchange(args[0],link,rules,k=>{if(k==args[1]) Environment.Exit(78);});
    if(args[1].StartsWith("out")||args[1]=="draft") node.Publish(node.Prepare([])!,Limit);
    else node.Accept(args[2]);
    throw new Exception("Checkpoint not hit");
}
var dir=Directory.CreateTempSubdirectory("BridgeCrash-");
string PathOf(string name)=>Path.Combine(dir.FullName,name);
try{
    using var desk=new Exchange(PathOf("D"),new(pair,"D",trusted,signer),rules);
    var repo=desk.Cache(project);
    string Git(params string[] cmd){
        var info=new ProcessStartInfo("git"){WorkingDirectory=repo,RedirectStandardOutput=true,RedirectStandardInput=true};
        foreach(var s in cmd) info.ArgumentList.Add(s);
        using var process=Process.Start(info)!;
        process.StandardInput.Close();
        var result=process.StandardOutput.ReadToEnd().Trim();
        process.WaitForExit();Check(process.ExitCode==0);
        return result;
    }
    var tree=Git("mktree");
    var tip=Git("-c","user.name=lab","-c","user.email=lab@example.invalid","commit-tree",tree,"-m","sample");
    Git("update-ref","refs/heads/main",tip);
    var file=desk.Publish(desk.Prepare(new(){{project,["main"]}})!,Limit,true);
    if(args.Length==1 && args[0]!="--full-disk"){
        Directory.CreateDirectory(args[0]);
        void Sample(string path,string name){
            using var zip=System.IO.Compression.ZipFile.OpenRead(path);
            using var input=zip.GetEntry("manifest.json")!.Open();
            using var output=new FileStream(Path.Combine(args[0],name+".json"),FileMode.CreateNew);
            input.CopyTo(output);
        }
        Sample(file,"snapshot");
        using var node=new Exchange(PathOf("sample"),link,rules);
        node.Accept(file);
        Sample(node.Publish(node.Prepare([])!,Limit),"receipt");
    }
    string[] points=["copy","in-file","state-write","in-intent","objects","pin","before-commit","in-done","draft","out-intent","out-file","out-done"];
    string priv=Convert.ToBase64String(signer.ExportPkcs8PrivateKey());
    string pub=Convert.ToBase64String(trusted.ExportSubjectPublicKeyInfo());
    Parallel.ForEach(points,new ParallelOptions{MaxDegreeOfParallelism=3},point=>{
        var home=PathOf(point);
        bool sending=point.StartsWith("out")||point=="draft";
        using(var clean=new Exchange(home,link,rules)) if(sending) clean.Accept(file);
        if(args.Contains("--full-disk")){
            const int diskFull=unchecked((int)0x80070070);
            try {
                using var faulted=new Exchange(home,link,rules,k=>{
                    if(k==point) throw new IOException("Simulated disk full",diskFull);
                });
                if(sending) faulted.Publish(faulted.Prepare([])!,Limit);else faulted.Accept(file);
                throw new Exception("Missing injection");
            }catch(IOException e) when(e.HResult==diskFull){}
        }else{
        var psi=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,RedirectStandardInput=true,CreateNoWindow=true};
        psi.ArgumentList.Add(home);psi.ArgumentList.Add(point);psi.ArgumentList.Add(file);
        using var child=Process.Start(psi)!;
        child.StandardInput.WriteLine(priv);child.StandardInput.WriteLine(pub);child.StandardInput.Close();
        if(!child.WaitForExit(180000)){child.Kill(true);throw new TimeoutException();}
        Check(child.ExitCode==78,"No interruption "+point);
        }
        using var next=new Exchange(home,link,rules);
        if(sending){
            if(point=="draft") next.Publish(next.Prepare([])!,Limit);
            next.Resend(next.ReadState().Sent.Keys.Single());
            Check(next.ReadState().Queue.Count==0);
        }else{
            if(point is "copy" or "in-file" or "state-write") next.Accept(file);
            Check(next.Accept(file)=="duplicate" && next.ReadState().Queue.Count==1);
        }
        Check(next.ReadState().Tips.Values.Single()==tip && next.ReadState().Pending==null);
        Console.WriteLine("PASS "+(args.Contains("--full-disk")?"disk ":"exit ")+point);
    });
}finally{
    foreach(var f in dir.EnumerateFiles("*",SearchOption.AllDirectories)) f.Attributes=FileAttributes.Normal;
    dir.Delete(true);
    Check(!Directory.Exists(dir.FullName));
}
