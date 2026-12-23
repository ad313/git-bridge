using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Net.NetworkInformation;
using Microsoft.Win32;

[JsonSerializable(typeof(Config))]
[JsonSerializable(typeof(Catalog))]
[JsonSourceGenerationOptions(WriteIndented=true)]
partial class Codec:JsonSerializerContext {}

record Entry(string Name,string Url,string Batch,string Default,string[] Branches,string Target);
record Catalog(int Version,string[] Protected,Entry[] Items)
{
    public static string PathFor(Config c)=>Path.Combine(c.Exchange,"catalog-v2.json");
    public static void Publish(Config c){
        if(!Directory.Exists(c.Exchange))return;
        var entries=new List<Entry>();
        foreach(var p in c.Projects){
            var ptr=Path.Combine(c.Exchange,p.Name+".active");
            if(!File.Exists(ptr))continue;
            var id=File.ReadAllText(ptr);
            if(!Guid.TryParseExact(id,"N",out _))continue;
            var dir=Path.Combine(c.Exchange,id);
            var ready=Path.Combine(dir,"ready");
            if(!File.Exists(ready)||File.ReadAllText(ready)!=p.ServerUrl)continue;
            var refs=File.ReadAllLines(Path.Combine(dir,p.Name+".refs"));
            if(refs.Length!=p.Download!.Length||!p.Download.All(b=>refs.Any(x=>x.EndsWith(" refs/heads/server/"+b,StringComparison.Ordinal))))continue;
            entries.Add(new(p.Name,p.ServerUrl,id,p.DefaultBranch,p.Download,p.Destination));
        }
        Store.Write(PathFor(c),JsonSerializer.Serialize(new Catalog(1,c.ProtectedBranches,entries.ToArray()),Codec.Default.Catalog));
    }
    public static Config Import(Config local,string json){
        var data=JsonSerializer.Deserialize(json,Codec.Default.Catalog);
        if(data==null||data.Version!=1||data.Items.Length>500)throw new Exception("Server 清单无效");
        var result=local with{ProtectedBranches=data.Protected,Projects=data.Items.Select(x=>{
            if(!Guid.TryParseExact(x.Batch,"N",out _)||string.IsNullOrWhiteSpace(x.Url))throw new Exception("仓库批次无效");
            var previous=local.Projects.FirstOrDefault(p=>p.Name==x.Name&&p.ServerUrl==x.Url);
            return new Repo(x.Name,x.Url,x.Default,"",false,Path.Combine(local.Root,x.Name+".git"),
                previous?.LaptopWork??Path.Combine(local.Work,x.Name),Download:x.Branches,Destination:x.Target);
        }).ToArray()};
        result.Validate();
        foreach(var x in data.Items){
            var dir=Path.Combine(local.Exchange,x.Batch);
            if(File.ReadAllText(Path.Combine(local.Exchange,x.Name+".active"))!=x.Batch||
                File.ReadAllText(Path.Combine(dir,"ready"))!=x.Url)throw new Exception("Server 正在更新批次，请稍后重试");
        }
        return result;
    }
}

record Config
{
    public int Version {get;init;}=2;
    public string Base {get;init;}="https://github.com/ad313/";
    public string User {get;init;}="";
    public string SyncUser {get;init;}="local";
    public string Root {get;init;}=Path.Combine(Store.Home,"hub");
    public string Work {get;init;}=Path.Combine(Store.Home,"work");
    public string Exchange {get;init;}=Path.Combine(Store.Home,"exchange");
    public string Adapter {get;init;}="";
    public string ServerIP {get;init;}="192.168.100.1";
    public string ClientIP {get;init;}="192.168.100.2";
    public string Share {get;init;}="GitBridge";
    public string Account {get;init;}="";
    public string[] ProtectedBranches {get;init;}=["main","master","develop"];
    public Repo[] Projects {get;init;}=[];
    public static string Address(string root,string name,string full)
    {
        var result=full.Length>0?full:root.TrimEnd('/')+"/"+name+(name.EndsWith(".git")?"":".git");
        if(!Uri.TryCreate(result,UriKind.Absolute,out var u)||u.Scheme!="https"||u.UserInfo+u.Query+u.Fragment!=""||
            result.Contains("..")||result.Contains('\\')||result.Any(char.IsWhiteSpace))throw new Exception("请使用不含账号、密码或参数的 HTTPS 地址");
        return u.AbsoluteUri;
    }
    public void Validate()
    {
        if(Version!=2)throw new Exception("配置版本不兼容");
        Address(Base,"sample","");
        if(!Regex.IsMatch(User,@"^[\w.@-]*$")||!Regex.IsMatch(SyncUser,@"^[\w-]+$"))throw new Exception("请检查账号提示和同步用户名");
        var paths=new List<string>();
        void Add(string path){
            if(!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\")||File.Exists(path))throw new Exception("请选择本地绝对目录");
            var d=new DirectoryInfo(path);
            if(d.Parent==null)throw new Exception("不能选择磁盘根目录");
            for(var a=d;a!=null;a=a.Parent)
                if(a.Exists&&a.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new Exception("请勿使用链接目录");
            var key=Path.TrimEndingDirectorySeparator(d.FullName)+"\\";
            if(paths.Any(x=>key.StartsWith(x,StringComparison.OrdinalIgnoreCase)||x.StartsWith(key,StringComparison.OrdinalIgnoreCase)))throw new Exception("目录重复或嵌套，请检查 "+path);
            paths.Add(key);
        }
        Add(Root);Add(Work);Add(Exchange);
        paths.Clear();Add(Exchange);
        if(!System.Net.IPAddress.TryParse(ServerIP,out var a)||!System.Net.IPAddress.TryParse(ClientIP,out var b)||
           a.GetAddressBytes().Length!=4||b.GetAddressBytes().Length!=4||a.Equals(b)||
           !a.GetAddressBytes().Take(3).SequenceEqual(b.GetAddressBytes().Take(3))||
           a.GetAddressBytes()[3] is 0 or 255||b.GetAddressBytes()[3] is 0 or 255)throw new Exception("直连地址应为同一 /24 内两个不同的有效主机地址");
        if(!Regex.IsMatch(Share,@"^[\w-]+$"))throw new Exception("共享名无效");
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var p in Projects){
            if(!Regex.IsMatch(p.Name,@"^[\w-][\w.-]*$")||p.Name.EndsWith('.')||!names.Add(p.Name))throw new Exception("仓库名无效或重复");
            Address(Base,p.Name,p.ServerUrl);
            Add(p.Hub);Add(p.LaptopWork);
            if(p.Download==null||!p.Download.Contains(p.DefaultBranch))throw new Exception("下载范围必须包含默认分支");
            foreach(var branch in p.Download)Git.CheckBranch(branch);
            if(p.Destination!="")Git.CheckBranch(p.Destination);
        }
    }
}
static class Store
{
    public static string Home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"GitBridge","v2");
    public static string FileName="";
    public static Config Read(){
        if(!File.Exists(FileName))return new();
        using var document=JsonDocument.Parse(File.ReadAllText(FileName));
        if(document.RootElement.ValueKind!=JsonValueKind.Object)throw new Exception("配置文件格式无效");
        using var buffer=new MemoryStream();
        using(var writer=new Utf8JsonWriter(buffer)){
            writer.WriteStartObject();
            var defaults=JsonSerializer.SerializeToElement(new Config(),Codec.Default.Config);
            foreach(var field in defaults.EnumerateObject()){
                if(document.RootElement.TryGetProperty(field.Name,out var value)&&value.ValueKind!=JsonValueKind.Null){
                    writer.WritePropertyName(field.Name);value.WriteTo(writer);
                }else field.WriteTo(writer);
            }
            writer.WriteEndObject();
        }
        return JsonSerializer.Deserialize(buffer.ToArray(),Codec.Default.Config)??throw new Exception("配置为空");
    }
    public static void Write(string path,string data){
        var tmp=path+"."+Guid.NewGuid().ToString("N");
        try{File.WriteAllText(tmp,data);File.Move(tmp,path,true);}finally{File.Delete(tmp);}
    }
    public static void Save(Config s){
        s.Validate();
        if(File.Exists(FileName)){
            File.Copy(FileName,FileName+"."+DateTime.UtcNow.Ticks+".bak");
            foreach(var f in Directory.GetFiles(Home,Path.GetFileName(FileName)+".*.bak").OrderDescending().Skip(5))File.Delete(f);
        }
        Write(FileName,JsonSerializer.Serialize(s,Codec.Default.Config));
    }
    public static NetworkInterface[] Nics()=>NetworkInterface.GetAllNetworkInterfaces().Where(n=>{
        if(n.NetworkInterfaceType!=NetworkInterfaceType.Ethernet||n.OperationalStatus is OperationalStatus.Unknown or OperationalStatus.NotPresent)return false;
        var path=@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Network\{4D36E972-E325-11CE-BFC1-08002BE10318}\"+n.Id+@"\Connection";
        if(!OperatingSystem.IsWindows())return false;
        var id=Registry.GetValue(path,"PnpInstanceID",null) as string;
        return id!=null&&Regex.IsMatch(id,@"^(PCI|USB|PCMCIA|ACPI)\\",RegexOptions.IgnoreCase);
    }).ToArray();
}
