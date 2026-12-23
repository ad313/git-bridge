using static Bridge.Objects;
using static Bridge.Wire;
namespace Bridge;
public record Entry(DateTimeOffset Time,string Kind,long Bytes,Manifest? Pack,Guid Project=default,string Branch="",string Tip="");
public record Changes(Guid Project,string Branch,string Tip,string[] Ids);
public record Waste(string File,long Bytes,string Digest);
public record Usage(long Total,Waste[] Drafts);
public partial class Ledger
{
    public List<Entry> Events {get;set;}=[];
}
public sealed partial class Exchange
{
    static void Note(Ledger s,Guid p,string branch,string tip,string kind)=>
        s.Events.Add(new(DateTimeOffset.Now,kind,0,null,p,branch,tip));
    static void Record(Ledger s,Manifest m,string kind,string path)=>
        s.Events.Add(new(DateTimeOffset.Now,kind,new FileInfo(path).Length,m));
    public void AttachUpstream(Guid project,string path,string[] branches)
    {
        var previous=Ready();
        Check(link.Local=="D"&&!previous.Bindings.ContainsKey(project));
        Bind(project,path,true);
        try{Refresh(project,branches);}
        catch{Save(previous);throw;}
    }
    public Manifest InspectFile(string file)
    {
        var m=Read(file,link); Policy(m);return m;
    }
    public Manifest InspectDraft(Draft d)
    {
        var path=PathOf("draft",d.Id);
        Check(Digest(path)==d.Hash);
        return Read(path,link,own:true);
    }
    public void ConfirmTransfer(Guid id,bool repair)
    {
        var s=Ready();var file=Resend(id);
        var kind=s.Events.Any(e=>e.Pack?.Package==id && e.Kind is "sent" or "repair" or "resent")?"resent":repair?"repair":"sent";
        Record(s,Read(file,link,own:true),kind,file);Save(s);
    }
    public Changes[] ListChanges(Manifest m)
    {
        return m.Items.SelectMany(i=>i.Heads.Select(h=>{
            var ids=i.Requires.Length==0 ? new[]{h.Tip}:Lines(Git(Cache(i.Project),["rev-list",h.Tip,..i.Requires.Select(b=>"^"+b)]));
            return new Changes(i.Project,h.Branch,h.Tip,ids);
        })).ToArray();
    }
    public string CommitText(Guid p,string oid,bool files=false)
    {
        Check(Oid(oid)&&rules.ContainsKey(p));
        return Git(Cache(p),"show",files?"--stat":"--no-patch","--no-ext-diff","--no-textconv",
            "--format=%H%n%an  ·  %aI%n%B",oid);
    }
    public Usage Inventory()
    {
        var s=Ready();
        var opts=new EnumerationOptions{RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint};
        var allowed=s.Events.Where(e=>e.Kind=="draft"&&e.Pack!=null&&e.Pack.Sequence<s.Sequence&&
            e.Pack.Package!=s.Pending?.Id).Select(e=>PathOf("draft",e.Pack!.Package)).ToHashSet();
        var all=new DirectoryInfo(root).EnumerateFiles("*",opts).ToArray();
        return new(all.Sum(f=>f.Length),all.Where(f=>allowed.Contains(f.FullName))
            .Select(f=>new Waste(f.FullName,f.Length,Digest(f.FullName))).ToArray());
    }
    public void CleanDrafts(Usage preview)
    {
        var current=Inventory();
        Check(current.Drafts.ToHashSet().SetEquals(preview.Drafts),"清理范围已改变，请重新统计");
        foreach(var f in current.Drafts){
            Check(Digest(f.File)==f.Digest);File.Delete(f.File);
        }
    }
}
