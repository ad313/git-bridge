using System.Diagnostics;
using System.Buffers.Binary;
using System.Text;
using static Bridge.Wire;
namespace Bridge;

internal static class Objects
{
    public static string Git(string repo,params string[] args)=>Run(repo,null,args);
    internal static string Run(string repo,Stream? input,params string[] args)
    {
        var p=new ProcessStartInfo("git"){WorkingDirectory=repo,UseShellExecute=false,
            RedirectStandardError=true,RedirectStandardOutput=true,RedirectStandardInput=true,CreateNoWindow=true};
        foreach(var k in p.Environment.Keys.Where(k=>k.StartsWith("GIT_",StringComparison.OrdinalIgnoreCase)).ToArray())
            p.Environment.Remove(k);
        // Read only the effective newline mode. Keep hooks, filters and other global settings isolated.
        if(args is not ["config","--default=false","--get","core.autocrlf"]){
            p.Environment["GIT_CONFIG_NOSYSTEM"]="1";
            p.Environment["GIT_CONFIG_GLOBAL"]=OperatingSystem.IsWindows()?"NUL":"/dev/null";
        }
        if(args[0] is "status" or "merge"){
            var mode=Git(repo,"config","--default=false","--get","core.autocrlf").ToLowerInvariant();
            Check(mode is "true" or "false" or "input" or "1" or "0" or "on" or "off" or "yes" or "no","请检查 core.autocrlf 配置");
            p.ArgumentList.Add("-c");
            p.ArgumentList.Add("core.autocrlf="+mode);
        }
        p.Environment["GIT_ALLOW_PROTOCOL"]=args[0]=="fetch"?"file":"";
        p.Environment["GIT_OPTIONAL_LOCKS"]="0";
        p.Environment["GIT_NO_REPLACE_OBJECTS"]="1";
        p.Environment["GIT_ALLOC_LIMIT"]="256m";
        foreach(var s in new[]{"-c","core.hooksPath="+(OperatingSystem.IsWindows()?"NUL":"/dev/null"),"-c","core.fsmonitor=false","-c","submodule.recurse=false","-c","gc.auto=0",
            "-c","pack.threads=1","-c","pack.compression=6","-c","protocol.allow=never"}.Concat(args)) p.ArgumentList.Add(s);
        using var proc=Process.Start(p)!;
        var stdout=proc.StandardOutput.ReadToEndAsync();
        var stderr=proc.StandardError.ReadToEndAsync();
        var pump=Task.Run(async ()=>{
            using var sink=proc.StandardInput.BaseStream;
            if(input!=null) await input.CopyToAsync(sink);
        });
        if(!proc.WaitForExit(120000)){proc.Kill(true);throw new TimeoutException();}
        pump.GetAwaiter().GetResult();
        if(proc.ExitCode!=0) throw new InvalidDataException(stderr.Result);
        return stdout.Result.TrimEnd('\n','\r');
    }
    public static void Init(string path)
    {
        Directory.CreateDirectory(path);
        Git(path,"init","-q","--bare","--template=","--object-format=sha1");
    }
    public static string[] Lines(string s)=>s.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
    public static string[] Header(Stream stream,Head[] heads)
    {
        var list=new List<string>();
        var line=new StringBuilder();
        for(int i=0;i<1048576;i++){
            int b=stream.ReadByte();Check(b>0);
            if(b!=10){line.Append((char)b);Check(line.Length<=8192);continue;}
            list.Add(line.ToString());
            if(line.Length==0) break;
            line.Clear();
        }
        Check(list[0]=="# v2 git bundle" && list[^1]=="");
        var refs=list.Skip(1).Where(l=>l.Length>0&&!l.StartsWith('-')).Order();
        Check(refs.SequenceEqual(heads.Select(h=>h.Tip+" refs/heads/"+h.Branch).Order()),"Unexpected heads");
        var required=list.Where(l=>l.StartsWith('-')).Select(l=>l.Substring(1,40)).ToArray();
        Check(required.All(Oid));
        return required;
    }
    // Verify the original pack entries by offset. index-pack can append local bases to a thin pack.
    public static bool Import(string repo,string path,Item item,string scratch)
    {
        using var f=File.OpenRead(path);
        var required=Header(f,item.Heads);
        Check(required.SequenceEqual(item.Requires));
        var local=Lines(Git(repo,"rev-list","--all")).ToHashSet();
        if(!required.All(local.Contains)) return false;
        Git(repo,"bundle","verify",path);
        var q=Path.Combine(scratch,item.Id.ToString("N"));
        Init(q);
        File.WriteAllText(Path.Combine(q,"objects/info/alternates"),Path.Combine(repo,"objects").Replace('\\','/')+"\n");
        var offset=f.Position;
        Span<byte> h=stackalloc byte[12];f.ReadExactly(h);f.Position=offset;
        int n=BinaryPrimitives.ReadInt32BigEndian(h[8..]);
        Check(h[..4].SequenceEqual("PACK"u8)&&n is >0 and <=500000);
        var hash=Run(q,f,"index-pack","--strict","--stdin","--fix-thin","--max-input-size=268435456").Split().Last();
        Check(Oid(hash));
        string pack="pack-"+hash;
        var index=Path.Combine(q,"objects/pack",pack+".idx");
        var rows=Lines(Git(q,"verify-pack","-v",index)).Select(l=>l.Split(' ',StringSplitOptions.RemoveEmptyEntries))
            .Where(t=>t.Length>=5&&Oid(t[0])).OrderBy(t=>long.Parse(t[4])).Take(n).ToArray();
        Check(rows.Length==n && rows.Sum(t=>long.Parse(t[2]))<=512L<<20,"Object limit");
        foreach(var a in item.Heads) Check(Git(q,"cat-file","-t",a.Tip)=="commit");
        var diff=Lines(Git(q,["rev-list","--objects","--no-object-names",..item.Heads.Select(a=>a.Tip),..required.Select(s=>"^"+s)]));
        Check(diff.Length==n && diff.ToHashSet().SetEquals(rows.Select(t=>t[0])),"Object closure");
        foreach(var ext in new[]{".pack",".idx"}){
            string rel=Path.Combine("objects/pack",pack+ext);
            string dest=Path.Combine(repo,rel);
            if(!File.Exists(dest)) File.Move(Path.Combine(q,rel),dest);
        }
        return true;
    }
}

