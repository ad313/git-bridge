using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using static Bridge.Wire;
using static Bridge.Objects;

namespace Bridge;
public record Binding(string Path,string Identity);
public record Route(string Source,string Target);
public record Update(Guid Project,string Branch,string Before,string After,string Index,string Identity,int Ahead,int Behind);
public record Handoff(Guid Project,string Source,string Target,string Base,string Expected,string Tip,string Index,
    string[] Local,string[] Scope);
public partial class Ledger
{
    public Dictionary<Guid,Binding> Bindings {get;set;}=[];
    public Dictionary<string,string> Applied {get;set;}=[];
    public HashSet<string> Offered {get;set;}=[];
    public Dictionary<Guid,Transfer> Tasks {get;set;}=[];
}

public sealed partial class Exchange
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle CreateFileW(string file,uint access,uint share,IntPtr security,
        uint creation,uint flags,IntPtr template);
    [DllImport("kernel32.dll")]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle,[Out] byte[] data);
    static string Local(string path)
    {
        Check(Path.IsPathFullyQualified(path)&&!path.StartsWith(@"\\")&&!path.Contains(';'),"需要本机绝对路径");
        path=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        Check(new DriveInfo(Path.GetPathRoot(path)!).DriveType==DriveType.Fixed,"仅支持本机固定磁盘");
        for(var dir=new DirectoryInfo(path);dir!=null;dir=dir.Parent)
            if(dir.Exists) Check(!dir.Attributes.HasFlag(FileAttributes.ReparsePoint),"不支持链接目录");
        return path;
    }
    static string Identity(string dir)
    {
        Local(dir);
        using var f=CreateFileW(dir,0,7,IntPtr.Zero,3,0x02000000,IntPtr.Zero);
        var data=new byte[52];
        Check(!f.IsInvalid && GetFileInformationByHandle(f,data),"仓库目录身份失效");
        return Convert.ToHexString(data[28..32])+Convert.ToHexString(data[44..])+Convert.ToHexString(data[4..12]);
    }
    static Binding Inspect(string path,bool bare)
    {
        path=Local(path);
        var meta=bare?path:Path.Combine(path,".git");
        Check(Directory.Exists(meta)&&Directory.Exists(Path.Combine(meta,"objects")),"需要独立 Git 仓库根目录");
        Local(Path.Combine(meta,"objects"));
        string[] unsupported=["shallow","commondir","objects/info/alternates","info/grafts","info/sparse-checkout","config.worktree"];
        Check(!unsupported.Any(x=>Path.Exists(Path.Combine(meta,x))),"不支持浅库、稀疏仓库或共享对象");
        var keys=Git(path,"config","--local","--no-includes","--name-only","--list");
        Check(!Regex.IsMatch(keys,@"(?im)^(include(if)?\.|filter\.|extensions\.|core\.(worktree|sparsecheckout)|remote\..*\.promisor|branch\..*\.mergeoptions|merge\..*\.driver|url\.)"),"不支持部分克隆或特殊 Git 配置");
        Check(Git(path,"rev-parse","--is-bare-repository")== (bare?"true":"false"),"仓库类型不符");
        return new(path,Identity(meta));
    }
    Binding Current(Ledger s,Guid p)
    {
        Check(s.Bindings.ContainsKey(p) && rules.ContainsKey(p),"未绑定");
        var b=s.Bindings[p];
        Check(Inspect(b.Path,link.Local=="D")==b,"仓库已被替换");
        return b;
    }
    static void Fetch(string dest,string source,string oid)
    {
        Check(Oid(oid));
        Git(dest,"fetch","--no-tags","--no-recurse-submodules","--no-write-fetch-head","--no-auto-maintenance",
            "--",Local(source),oid);
    }
    static string[] Range(string repo,string from,string to)=>Lines(Git(repo,"rev-list","--reverse",from+".."+to));
    static bool Contains(string repo,string ahead,string ancestor)=>Range(repo,ahead,ancestor).Length==0;
    static string[] Tree(string repo,string tip)
    {
        var entries=Git(repo,"ls-tree","-rz",tip).Split('\0',StringSplitOptions.RemoveEmptyEntries);
        Check(entries.All(x=>x.StartsWith("100644 ")||x.StartsWith("100755 ")),"不支持子模块或符号链接");
        var names=entries.Select(x=>x[(x.IndexOf('\t')+1)..]).ToArray();
        Check(!names.Any(x=>x.Split('/').Last().Equals(".gitmodules",StringComparison.OrdinalIgnoreCase)),"不支持子模块");
        foreach(var name in names.Where(x=>x.Split('/').Last()==".gitattributes"))
            Check(!Regex.IsMatch(Git(repo,"show",tip+":"+name),@"(?i)filter\s*=\s*lfs"),"不支持 Git LFS");
        return names;
    }
    static void Paths(string path,string[] before,string[] after)
    {
        var spellings=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var files=before.Concat(after).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tracked=before.ToHashSet();
        foreach(var file in before.Concat(after).Distinct()){
            var current=path;
            foreach(var part in file.Split('/')){
                Check(part.Length>0&&part is not ("." or "..")&&!part.EndsWith('.')&&!part.EndsWith(' ')&&
                    !part.Contains('\uFFFD')&&part.IndexOfAny(Path.GetInvalidFileNameChars())<0,"非法路径");
                var parent=current;
                current=Path.Combine(parent,part);
                var relative=Path.GetRelativePath(path,current).Replace('\\','/');
                Check(!spellings.TryGetValue(current,out var exact)||exact==current,"大小写冲突");
                spellings[current]=current;
                Check(relative==file||!files.Contains(relative),"文件与目录冲突");
                if(!Directory.Exists(parent)) continue;
                var entry=new DirectoryInfo(parent).EnumerateFileSystemInfos(part).SingleOrDefault();
                if(entry==null) continue;
                Check(entry.Name==part&&!entry.Attributes.HasFlag(FileAttributes.ReparsePoint),"大小写或链接冲突");
                if(relative==file)
                    Check(tracked.Contains(file)&&entry is FileInfo&&!entry.Attributes.HasFlag(FileAttributes.ReadOnly),"忽略文件、目录或只读文件冲突");
                else Check(entry is DirectoryInfo,"目录被占用");
            }
        }
    }
    static (string Branch,string Tip,string Index) Clean(string path)
    {
        var meta=Path.Combine(path,".git");
        string[] busy=["MERGE_HEAD","REBASE_HEAD","rebase-merge","rebase-apply","CHERRY_PICK_HEAD","REVERT_HEAD","sequencer","BISECT_LOG","index.lock","AUTO_MERGE"];
        Check(!busy.Any(f=>Path.Exists(Path.Combine(meta,f))),"存在进行中的 Git 操作");
        var branch=Git(path,"branch","--show-current");
        Check(Branch(branch),"分离头或不支持的分支");
        Check(Git(path,"status","--porcelain=v1","-z","--untracked-files=all").Length==0,"工作区或暂存区有变化");
        Check(Git(path,"ls-files","-v","-z").Split('\0').All(x=>x.Length==0||x[0]=='H'),"存在跳过检查的索引项");
        return (branch,Git(path,"rev-parse","HEAD"),Digest(Path.Combine(meta,"index")));
    }
    void Unique(Ledger s,Guid p,string path)
    {
        Check(rules.ContainsKey(p)&&!s.Bindings.ContainsKey(p),"更换上游或目录需要新项目 ID");
        Check(!s.Bindings.Values.Any(b=>StringComparer.OrdinalIgnoreCase.Equals(b.Path,path)),"目录已绑定");
        Check(!path.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&
            !root.StartsWith(path+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&!StringComparer.OrdinalIgnoreCase.Equals(path,root),"目录重叠");
    }
    public void Bind(Guid p,string path,bool confirmed)
    {
        Check(confirmed,"需确认项目和目录");
        var s=Ready();path=Local(path);Unique(s,p,path);
        var b=Inspect(path,link.Local=="D");
        if(link.Local=="L"){
            var branch=Git(path,"branch","--show-current");
            Check(rules[p].Branches.Contains(branch),"分支未授权");
            var head=Git(path,"rev-parse","HEAD");
            Tree(path,head);
            Fetch(Cache(p),path,head);
            if(s.Tips.TryGetValue(K(p,branch),out var known))
                Check(Oid(Git(Cache(p),"merge-base",head,known)),"无共同历史");
            Git(Cache(p),"update-ref",Ref(branch),head);
        }
        s.Bindings[p]=b; Save(s);
    }
    public void Checkout(Guid p,string path,string branch)
    {
        var s=Ready();path=Local(path);Unique(s,p,path);
        Check(link.Local=="L"&&rules[p].Branches.Contains(branch));
        var key=K(p,branch);
        var tip=s.Tips[key];
        Check(!Path.Exists(path)||Directory.Exists(path)&&!Directory.EnumerateFileSystemEntries(path).Any(),"目录必须为空");
        Paths(path,[],Tree(Cache(p),tip));
        Directory.CreateDirectory(path);
        Git(path,"init","-q","--template=","--object-format=sha1","-b",branch);
        Fetch(path,Cache(p),tip);
        Git(path,"merge","--ff-only","--no-overwrite-ignore",tip);
        Check(Git(path,"rev-parse","HEAD")==tip);
        s.Bindings[p]=Inspect(path,false);s.Applied[key]=tip;Note(s,p,branch,tip,"checkout");Save(s);
    }
    public Update Preview(Guid p)
    {
        Check(link.Local=="L");
        var s=Ready();var b=Current(s,p);
        var (branch,head,index)=Clean(b.Path);
        Check(rules[p].Branches.Contains(branch));
        var after=s.Tips[K(p,branch)];
        var repo=Cache(p);
        Fetch(repo,b.Path,head);
        Paths(b.Path,Tree(repo,head),Tree(repo,after));
        return new(p,branch,head,after,index,b.Identity,Range(repo,after,head).Length,Range(repo,head,after).Length);
    }
    public void Advance(Update plan)
    {
        Check(plan.Ahead==0&&plan.Behind>0&&Preview(plan.Project)==plan,"仅允许重新核对后的快进");
        var s=Ready();var path=s.Bindings[plan.Project].Path;
        Fetch(path,Cache(plan.Project),plan.After);
        Check(Clean(path)==(plan.Branch,plan.Before,plan.Index),"预览已失效");
        Git(path,"merge","--ff-only","--no-overwrite-ignore",plan.After);
        Check(Git(path,"rev-parse","HEAD")==plan.After);
        s.Applied[K(plan.Project,plan.Branch)]=plan.After;Note(s,plan.Project,plan.Branch,plan.After,"advance");Save(s);
    }
}
