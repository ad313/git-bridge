using System.Text.Json;
using System.Security.Cryptography;
using static Bridge.Wire;
using static Bridge.Objects;
namespace Bridge;

public record Rule(Guid Project,int Revision,string[] Branches,Route[]? Writes=null,string[]? Protected=null);
public record Draft(Guid Id,long Size,string Hash,bool Full);
public record Job(bool Outgoing,Guid Id,string Digest,string File);
public record Hold(long Sequence,string[] Oids);
public partial class Ledger
{
    public string Identity {get;set;}="";
    public long Sequence {get;set;}
    public long Generation {get;set;}=1;
    public long Remote {get;set;}
    public List<Message> Queue {get;set;}=[];
    public Dictionary<string,Hold> Known {get;set;}=[];
    public Dictionary<string,long> Progress {get;set;}=[];
    public Dictionary<string,string> Tips {get;set;}=[];
    public Dictionary<Guid,string> Received {get;set;}=[];
    public Dictionary<Guid,string> Sent {get;set;}=[];
    public Dictionary<string,Message> Results {get;set;}=[];
    public Dictionary<string,string> Anchors {get;set;}=[];
    public Job? Pending {get;set;}
}

public sealed partial class Exchange : IDisposable
{
    readonly string root,db,temp;
    readonly FileStream guard;
    readonly Link link;
    readonly Dictionary<Guid,Rule> rules;
    readonly Action<string>? fault;
    readonly Func<long> available;
    public Exchange(string home,Link pair,Rule[] projects,Action<string>? inject=null,Func<long>? freeBytes=null)
    {
        link=pair;fault=inject;
        Check(pair.Local is "D" or "L" && pair.Pair!=default && pair.Signer.KeySize>=2048 && pair.Trusted.KeySize>=2048);
        rules=projects.ToDictionary(p=>p.Project);
        foreach(var r in projects) Check(r.Revision>0 && r.Project!=default && r.Branches.All(Branch));
        root=Path.GetFullPath(home);
        available=freeBytes??(()=>new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace);
        db=Path.Combine(root,"state.json");
        temp=Path.Combine(root,"p2-scratch-"+pair.Pair.ToString("N"));
        Directory.CreateDirectory(root);
        guard=File.Open(Path.Combine(root,"exclusive.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        try{
            var identity=$"{pair.Pair}/{pair.Local}/{Key(pair.Signer)}/{Key(pair.Trusted)}";
            if(!File.Exists(db)) Save(new(){Identity=identity});
            var s=ReadState();
            Check(s.Identity==identity,"Pair changed");
            foreach(var r in projects) if(!File.Exists(Path.Combine(Cache(r.Project),"HEAD"))) Init(Cache(r.Project));
            foreach(var folder in new[]{"draft","in","out","stage"}) Directory.CreateDirectory(Path.Combine(root,folder));
            Reset();
            if(s.Pending!=null) Finish(s);
        }catch{Dispose();throw;}
    }
    static string Key(RSA k)=>Convert.ToHexString(SHA256.HashData(k.ExportSubjectPublicKeyInfo()));
    public void Dispose()=>guard.Dispose();
    public string Cache(Guid id)=>Path.Combine(root,id.ToString("N")+".git");
    string PathOf(string folder,Guid id)=>Path.Combine(root,folder,id.ToString("N")+".gbx");
    public string Published(Guid id)=>PathOf("out",id);
    public Ledger ReadState()=>JsonSerializer.Deserialize<Ledger>(File.ReadAllBytes(db))!;
    static string K(Guid p,string b)=>p.ToString("N")+"/"+b;
    void Space(long length)=>Check(available()>length+(128L<<20),"Disk reserve");
    void Reset()
    {
        if(Directory.Exists(temp)){
            var opts=new EnumerationOptions{RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint};
            Check((File.GetAttributes(temp)&FileAttributes.ReparsePoint)==0);
            foreach(var f in Directory.EnumerateFiles(temp,"*",opts))
                if((File.GetAttributes(f)&FileAttributes.ReadOnly)!=0) File.SetAttributes(f,FileAttributes.Normal);
            Directory.Delete(temp,true);
        }
        Directory.CreateDirectory(Path.Combine(temp,"data"));
    }
    void Save(Ledger s)
    {
        using(var f=new FileStream(db+".new",FileMode.Create,FileAccess.Write)){
            JsonSerializer.Serialize(f,s);f.Flush(true);
        }
        fault?.Invoke("state-write");
        File.Move(db+".new",db,true);
    }
    Ledger Ready()
    {
        var s=ReadState();
        if(s.Pending!=null) throw new InvalidOperationException("Reopen to recover");
        return s;
    }
    void Policy(Manifest m)
    {
        foreach(var i in m.Items)
            Check(rules.TryGetValue(i.Project,out var r)&&r.Revision==i.Revision &&
                i.Heads.All(h=>r.Branches.Contains(h.Branch)),"Rule");
        foreach(var a in m.Messages)
            Check(rules.TryGetValue(a.Project,out var r)&&r.Branches.Contains(a.Branch),"Message rule");
    }
    public void NewGeneration()
    {
        var s=Ready();s.Generation++;s.Queue.Clear();s.Known.Clear();s.Anchors.Clear();Save(s);
    }
    static string Ref(string branch)=>"refs/heads/"+branch;
    public void Advertise(Guid p,string branch)
    {
        var s=Ready();Check(rules[p].Branches.Contains(branch));
        var tip=Git(Cache(p),"rev-parse","--verify",Ref(branch));
        Git(Cache(p),"update-ref","refs/keep/"+tip,tip);
        s.Anchors[K(p,branch)]=tip;
        Page(s,p,branch,tip,0);Save(s);
    }
    void Page(Ledger s,Guid p,string branch,string tip,int page)
    {
        var repo=Cache(p);
        Check(Git(repo,"rev-parse","--verify","refs/keep/"+tip)==tip);
        var ids=Lines(Git(repo,"rev-list","--max-count=17","--skip="+(page*16),tip));
        Check(ids.Length>0);
        s.Queue.Add(new(ids.Length>16?"more":"have",p,branch,ids.Take(16).ToArray(),Page:page,Epoch:s.Generation,
            Anchor:tip));
    }
    public Draft? Prepare(Dictionary<Guid,string[]> selected)=>Build(selected,null);
    Draft? Build(Dictionary<Guid,string[]> selected,Handoff? delivery)
    {
        var s=Ready();Reset();Space(Limit);
        List<Item> items=[];
        foreach(var (p,branches) in selected){
            var rule=rules[p];Check(branches.Length>0&&branches.All(rule.Branches.Contains));
            var repo=Cache(p);
            var heads=new List<Head>();
            foreach(var b in branches){
                var tip=Git(repo,"rev-parse","--verify",Ref(b));
                var known=s.Known.GetValueOrDefault(K(p,b))?.Oids??[];
                if(delivery!=null){
                    Check(delivery.Tip==tip && delivery.Project==p && delivery.Source==b);
                    heads.Add(new(b,tip,delivery.Expected){Target=delivery.Target,Base=delivery.Base});
                }else if(known.FirstOrDefault()!=tip) heads.Add(new(b,tip,known.FirstOrDefault()));
            }
            if(heads.Count==0) continue;
            var history=Lines(Git(repo,["rev-list",..heads.Select(h=>h.Tip)])).ToHashSet();
            var bases=s.Known.Where(t=>t.Key.StartsWith(K(p,""),StringComparison.Ordinal))
                .SelectMany(t=>t.Value.Oids).Where(history.Contains).Distinct().Except(heads.Select(h=>h.Tip)).ToArray();
            if(bases.Length>0) bases=Lines(Git(repo,["merge-base","--independent",..bases]));
            // An ancestor head cannot be excluded when another selected ref points to it.
            bases=bases.Where(b=>!Lines(Git(repo,"rev-list",b)).Intersect(heads.Select(h=>h.Tip)).Any()).ToArray();
            var id=Guid.NewGuid();
            var file=Path.Combine(temp,"data",id.ToString("N")+".bundle");
            Git(repo,["bundle","create",file,..heads.Select(h=>Ref(h.Branch)),..bases.Select(b=>"^"+b)]);
            using var input=File.OpenRead(file);
            var required=Header(input,heads.ToArray());
            Git(repo,"bundle","verify",file);
            items.Add(new(id,p,rule.Revision,heads.ToArray(),required,input.Length,Digest(file)));
            foreach(var h in heads) Git(repo,"update-ref","refs/keep/"+h.Tip,h.Tip);
        }
        if(items.Count==0 && s.Queue.Count==0) return null;
        var m=new Manifest(Guid.NewGuid(),link.Pair,link.Local,link.Remote,s.Generation,++s.Sequence,
            DateTimeOffset.UtcNow,items.ToArray(),s.Queue.ToArray());
        var path=PathOf("draft",m.Package);
        Write(path,m,link.Signer,temp);
        Read(path,link,own:true);
        Record(s,m,"draft",path);fault?.Invoke("draft");
        Save(s);
        return new(m.Package,new FileInfo(path).Length,Digest(path),items.Any(i=>i.Requires.Length==0));
    }
    public string Publish(Draft draft,long budget,bool confirmFull=false,bool confirmOver=false)
    {
        var s=Ready();
        var file=PathOf("draft",draft.Id);
        Check(Digest(file)==draft.Hash && (confirmOver||new FileInfo(file).Length<=budget),"Budget or hash");
        var m=Read(file,link,own:true);Policy(m);
        Check(m.Package==draft.Id && m.Generation==s.Generation && s.Sequence==m.Sequence &&
            (confirmFull||m.Items.All(i=>i.Requires.Length>0)),"Stale or full");
        Check(!File.Exists(Published(m.Package)));
        s.Pending=new(true,m.Package,draft.Hash,file);
        Save(s);fault?.Invoke("out-intent");
        Finish(s);
        return Published(m.Package);
    }
    public string Resend(Guid id)
    {
        var s=Ready();var file=Published(id);
        Check(Digest(file)==s.Sent[id]);
        var m=Read(file,link,own:true);Policy(m);Check(m.Generation==s.Generation);
        return file;
    }
    public string Accept(string file,string? previewDigest=null)
    {
        var s=Ready();Reset();
        Space(Limit*3);
        var stage=Path.Combine(temp,"copy");
        using(var src=File.OpenRead(file)){
            Check(src.Length<=Limit);
            using var target=File.Create(stage);src.CopyTo(target);target.Flush(true);
        }
        fault?.Invoke("copy");
        var m=Read(stage,link,temp);
        Policy(m);
        var hash=Digest(stage);
        Check(previewDigest==null||hash==previewDigest,"文件在预览后发生变化，请重新打开");
        if(s.Received.TryGetValue(m.Package,out var prior)){Check(prior==hash,"ID collision");Record(s,m,"duplicate",stage);Save(s);return "duplicate";}
        Check(m.Generation>=s.Remote,"Retired generation");
        var dest=Path.Combine(root,"in",$"{m.Package:N}-{hash}.gbx");
        if(File.Exists(dest)) Check(Digest(dest)==hash);else File.Move(stage,dest);
        fault?.Invoke("in-file");
        s.Pending=new(false,m.Package,hash,dest);
        Save(s);fault?.Invoke("in-intent");
        return Finish(s);
    }
    string Finish(Ledger s)
    {
        var j=s.Pending!;
        if(j.Outgoing){
            var output=Published(j.Id);
            if(!File.Exists(output)){
                Policy(Read(j.File,link,own:true));
                Check(Digest(j.File)==j.Digest);
                File.Move(j.File,output);
            }
            fault?.Invoke("out-file");
            Check(Digest(output)==j.Digest);
            var m=Read(output,link,own:true);Policy(m);
            s.Sent[j.Id]=j.Digest;Record(s,m,"export",output);
            if(link.Local=="D") foreach(var item in m.Items) foreach(var h in item.Heads)
                s.Offered.Add(K(item.Project,h.Branch)+"/"+h.Tip);
            foreach(var a in m.Messages){
                int n=s.Queue.FindIndex(b=>JsonSerializer.Serialize(b)==JsonSerializer.Serialize(a));
                if(n>=0) s.Queue.RemoveAt(n);
            }
            s.Pending=null;Save(s);fault?.Invoke("out-done");
            return "published";
        }
        try{
            Reset();Check(Digest(j.File)==j.Digest);
            var m=Read(j.File,link,temp);Policy(m);
            if(m.Generation>s.Remote){
                Retire(s,m.Generation);
                s.Remote=m.Generation;s.Known.Clear();s.Progress.Clear();
                s.Queue.RemoveAll(a=>a.Epoch!=0 && a.Kind is "received" or "missing" or "next");
            }
            foreach(var a in m.Messages) ProcessMessage(s,m,a);
            var statuses=new List<string>();
            foreach(var item in m.Items){
                var p=item.Project;
                var fresh=item.Heads.Where(h=>s.Progress.GetValueOrDefault(K(p,h.Branch))<m.Sequence).ToArray();
                if(fresh.Length==0){statuses.Add("late");continue;}
                var repo=Cache(p);
                if(!Import(repo,Path.Combine(temp,item.FileName),item,temp)){
                    foreach(var h in fresh){
                        var key=K(p,h.Branch);
                        var tips=Lines(Git(repo,"for-each-ref","--format=%(objectname)",Ref(h.Branch))).Take(1).ToArray();
                        s.Queue.Add(new("missing",p,h.Branch,tips,m.Package,item.Id,Epoch:m.Generation));
                    }
                    statuses.Add("missing");continue;
                }
                fault?.Invoke("objects");
                foreach(var h in fresh){
                    var key=K(p,h.Branch);
                    Git(repo,"update-ref","refs/keep/"+h.Tip,h.Tip);
                    fault?.Invoke("pin");
                    if(link.Local=="D" && h.Target!=null) Register(s,m,item,h);
                    s.Progress[key]=m.Sequence;s.Tips[key]=h.Tip;
                    Remember(s,key,m.Sequence,[h.Tip]);
                    s.Queue.Add(new("received",p,h.Branch,[h.Tip],m.Package,item.Id,Epoch:m.Generation));
                }
                statuses.Add("received");
            }
            s.Sequence++; // Invalidate previews built against older remote evidence.
            Record(s,m,statuses.Contains("missing")?"missing":"import",j.File);s.Received[m.Package]=j.Digest;s.Pending=null;
            fault?.Invoke("before-commit");Save(s);fault?.Invoke("in-done");
            return statuses.Count==0?"control":string.Join(",",statuses);
        }catch(InvalidDataException){
            var prior=ReadState();prior.Pending=null;Save(prior);throw;
        }
    }
    static void Remember(Ledger s,string key,long seq,string[] tips)
    {
        if((s.Known.GetValueOrDefault(key)?.Sequence??0)<=seq) s.Known[key]=new(seq,tips);
    }
    void ProcessMessage(Ledger s,Manifest m,Message a)
    {
        var key=K(a.Project,a.Branch);
        if(a.Kind=="next"){
            if(a.Epoch==s.Generation && s.Anchors.GetValueOrDefault(key)==a.Oids[0]) Page(s,a.Project,a.Branch,a.Oids[0],a.Page);
            return;
        }
        if(a.Kind is "have" or "more"){
            if(a.Epoch!=m.Generation || (s.Known.GetValueOrDefault(key)?.Sequence??0)>m.Sequence) return;
            var repo=Cache(a.Project);
            var heads=Lines(Git(repo,"for-each-ref","--format=%(objectname)",Ref(a.Branch)));
            var ids=heads.Length==0 ? [] : Lines(Git(repo,"rev-list",heads[0])).ToHashSet();
            var shared=a.Oids.Where(ids.Contains).ToArray();
            Remember(s,key,m.Sequence,shared);
            if(shared.Length==0 && a.Kind=="more")
                s.Queue.Add(new("next",a.Project,a.Branch,[a.Anchor!],Page:a.Page+1,Epoch:m.Generation));
            return;
        }
        if(a.Epoch!=s.Generation) return;
        Check(s.Sent.TryGetValue(a.Package,out var digest)&&Digest(Published(a.Package))==digest,"Unknown original");
        var orig=Read(Published(a.Package),link,own:true);
        var head=orig.Items.FirstOrDefault(i=>i.Id==a.Item&&i.Project==a.Project)?.Heads.FirstOrDefault(h=>h.Branch==a.Branch);
        Check(head!=null && (a.Kind=="missing"||head.Tip==a.Oids[0]) && orig.Generation==a.Epoch,"Unmatched receipt");
        var task=a.Item+"/"+key;
        if(s.Results.TryGetValue(task,out var prev)&&prev.Version>=a.Version) return;
        s.Results[task]=a;
        if(a.Kind is "included" or "pushed"){
            var target=K(a.Project,head!.Target??head.Branch);
            if(s.Tips.GetValueOrDefault(target)==head.Expected)
                s.Tips[target]=a.Oids[0];
            if(target!=key) return;
        }
        Remember(s,key,m.Sequence,a.Oids);
    }
}
