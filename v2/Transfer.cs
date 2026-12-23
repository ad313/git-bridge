using System.Text.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

static class Transfer
{
    public static string Current(Config c,Repo p){
        var path=Path.Combine(c.Exchange,p.Name+".active");
        if(!File.Exists(path))return "";
        var id=File.ReadAllText(path);
        if(!Guid.TryParseExact(id,"N",out _))throw new Exception("批次编号无效");
        return id;
    }
    public static void Export(Config c,Repo p,bool retry=false){
        var id=retry?Current(c,p):Guid.NewGuid().ToString("N");
        if(id=="")throw new Exception("没有可重试的批次");
        var dir=Path.Combine(c.Exchange,id);
        Directory.CreateDirectory(Path.Combine(dir,"inbox"));
        Store.Write(Path.Combine(c.Exchange,p.Name+".active"),id);
        Catalog.Publish(c);
        Git.Export(p,dir,retry);
        Store.Write(Path.Combine(dir,"ready"),p.ServerUrl);
        Catalog.Publish(c);
    }
    static string Digest(string path){
        using var f=File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(f));
    }
    static void Copy(string from,string to,long limit){
        var src=new FileInfo(from);
        if(!src.Exists||src.Length>limit||src.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new Exception("缺少文件、大小超限或链接文件 "+src.Name);
        if(File.Exists(to)){
            if(Digest(to)!=Digest(from))throw new Exception("同名交接文件内容不同，拒绝覆盖");
            return;
        }
        var temp=to+"."+Guid.NewGuid().ToString("N");
        try{
            File.Copy(from,temp);
            if(Digest(from)!=Digest(temp))throw new Exception("复制校验失败");
            File.Move(temp,to);
        }finally{File.Delete(temp);}
    }
    public static Catalog Read(string root){
        var file=new FileInfo(Path.Combine(root,"catalog-v2.json"));
        if(!file.Exists||file.Length>2097152)throw new Exception("缺少有效的共享清单");
        var catalog=JsonSerializer.Deserialize(File.ReadAllText(file.FullName),Codec.Default.Catalog);
        if(catalog==null||catalog.Version!=1||catalog.Items.Length is 0 or >500)throw new Exception("请先获取选中仓库的服务器代码");
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var x in catalog.Items){
            if(!Guid.TryParseExact(x.Batch,"N",out _)||!Regex.IsMatch(x.Name,@"\A[\w-][\w.-]{0,118}\z")||x.Name.EndsWith('.')||!names.Add(x.Name))throw new Exception("共享清单仓库名或批次无效");
        }
        return catalog;
    }
    // SMB carries bundles only. Git never operates in an SMB working directory.
    public static void Stage(Config c,string root,Repo[] selected){
        c.Validate();
        Catalog.Publish(c);
        var cat=Read(c.Exchange);
        var items=cat.Items.Where(x=>selected.Any(p=>p.Name==x.Name)).ToArray();
        if(items.Length==0||items.Length!=selected.Length)throw new Exception("请先成功获取全部勾选仓库，或取消勾选未就绪项");
        Directory.CreateDirectory(root);
        foreach(var x in items){
            var src=Path.Combine(c.Exchange,x.Batch);
            if(File.Exists(Path.Combine(src,"inbox",x.Name+".bundle.ready")))throw new Exception(x.Name+" 已收件，请先复核并准备新批次");
            var dst=Directory.CreateDirectory(Path.Combine(root,x.Batch)).FullName;
            Directory.CreateDirectory(Path.Combine(dst,"inbox"));
            var bundle=Path.Combine(dst,"mirror.bundle");
            Git.Run(Path.Combine(src,x.Name+".git"),"bundle","create",bundle.Replace('\\','/'),"--branches=server/*");
            Store.Write(bundle+".sha256",Digest(bundle));
            Copy(Path.Combine(src,x.Name+".refs"),Path.Combine(dst,x.Name+".refs"),4194304);
            Store.Write(Path.Combine(dst,"ready"),x.Url);
            Store.Write(Path.Combine(root,x.Name+".active"),x.Batch);
        }
        Store.Write(Path.Combine(root,"catalog-v2.json"),JsonSerializer.Serialize(cat with{Items=items},Codec.Default.Catalog));
    }
    public static Config Download(Config local,string remote,string cache){
        var cat=Read(remote);
        Directory.CreateDirectory(cache);
        foreach(var x in cat.Items){
            var src=Path.Combine(remote,x.Batch);
            var dst=Directory.CreateDirectory(Path.Combine(cache,x.Batch)).FullName;
            Directory.CreateDirectory(Path.Combine(dst,"inbox"));
            foreach(var name in new[]{x.Name+".refs","mirror.bundle.sha256","ready","mirror.bundle"})
                Copy(Path.Combine(src,name),Path.Combine(dst,name),name=="mirror.bundle"?16L<<30:4194304);
            var bundle=Path.Combine(dst,"mirror.bundle");
            if(File.ReadAllText(bundle+".sha256")!=Digest(bundle))throw new Exception("镜像包 SHA-256 校验失败");
            Store.Write(Path.Combine(cache,x.Name+".active"),x.Batch);
        }
        var json=JsonSerializer.Serialize(cat,Codec.Default.Catalog);
        var result=Catalog.Import(local with{Exchange=cache},json);
        Store.Write(Catalog.PathFor(result),json);
        return result;
    }
    public static void Send(string src,string dst,Entry x){
        var file=x.Name+".bundle";
        var a=Path.Combine(src,x.Batch,"inbox",file);
        var b=Path.Combine(dst,x.Batch,"inbox",file);
        if(!File.Exists(a+".ready"))throw new Exception("交接包尚未生成");
        Copy(a,b,4L<<30);
        Copy(a+".ready",b+".ready",4096);
    }
    public static void Collect(string root,Config server){
        foreach(var x in Read(root).Items){
            var dir=Path.Combine(root,x.Batch,"inbox");
            if(!File.Exists(Path.Combine(dir,x.Name+".bundle.ready")))continue;
            if(!server.Projects.Any(p=>p.Name==x.Name&&p.ServerUrl==x.Url&&Current(server,p)==x.Batch))
                throw new Exception("配置或批次已变化，保留收件箱 "+dir);
            Send(root,server.Exchange,x);
        }
    }
}
