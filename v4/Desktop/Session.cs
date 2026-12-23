using System.Security.Cryptography;
using System.Text.Json;
using Bridge;
using static Bridge.Wire;
namespace BridgeDesktop;
record Project(string Name,Rule Rule)
{
    public Guid Id=>Rule.Project;
}
record Settings(Guid Pair,List<Project> Projects,string Role="D",long Budget=524288,Guid Device=default,string? Peer=null);
sealed class Session : IDisposable
{
    readonly string root,file;
    readonly FileStream guard;
    readonly RSA local,peer;
    public bool Testing {get;}
    public bool Ready=>Testing||Config.Peer!=null;
    public string Fingerprint=>Print(local);
    static string Print(RSA key)=>Convert.ToHexString(SHA256.HashData(key.ExportSubjectPublicKeyInfo()));
    record Card(string Version,Guid Pair,string Role,string Key,string? Recipient,List<Project> Projects);
    record Signed(byte[] Data,byte[] Signature);
    public Settings Config {get;private set;}
    public bool Desktop=>Config.Role=="D";
    public Exchange Service {get;private set;}=null!;
    public Session(string home,bool testing=false,string role="D")
    {
        root=home;Directory.CreateDirectory(root);
        guard=File.Open(Path.Combine(root,"app.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        file=Path.Combine(root,"settings.json");
        Testing=testing;
        var existing=File.Exists(file);
        Config=existing?JsonSerializer.Deserialize<Settings>(File.ReadAllBytes(file))!:new(Guid.NewGuid(),[],role,Device:Guid.NewGuid());
        Check(Config.Device!=default && (testing||Config.Role==role),"请使用独立的 P5 目录，不能切换设备身份");
        if(testing){local=RSA.Create(2048);peer=RSA.Create(2048);}
        else{
            var name="GitBridge.V4.P5."+Config.Device.ToString("N");
            using var key=existing?CngKey.Open(name):CngKey.Create(CngAlgorithm.Rsa,name,new CngKeyCreationParameters{
                Parameters={new CngProperty("Length",BitConverter.GetBytes(2048),CngPropertyOptions.None)}});
            local=new RSACng(key);
            peer=RSA.Create();
            if(Config.Peer!=null) Load(peer,Config.Peer);
        }
        if(!existing) Save(Config);
        if(Ready) Service=Open(Config);
    }
    static void Load(RSA key,string encoded){
        var bytes=Convert.FromBase64String(encoded);
        key.ImportSubjectPublicKeyInfo(bytes,out var used);
        Check(used==bytes.Length&&key.KeySize==2048);
    }
    public string ExportCard(string folder){
        Check(Desktop||Ready,"先导入台式机邀请");
        var card=new Card("GBPair1",Config.Pair,Config.Role,Convert.ToBase64String(local.ExportSubjectPublicKeyInfo()),
            Ready?Print(peer):null,Desktop?Config.Projects:[]);
        var data=JsonSerializer.SerializeToUtf8Bytes(card);
        var signed=new Signed(data,local.SignData(data,HashAlgorithmName.SHA256,RSASignaturePadding.Pss));
        var path=Path.Combine(folder,Config.Role+"-"+Guid.NewGuid().ToString("N")+".gbpair");
        using var stream=new FileStream(path,FileMode.CreateNew);
        JsonSerializer.Serialize(stream,signed);
        return path;
    }
    public string ImportCard(string path,string? confirmed=null){
        using var stream=File.OpenRead(path);
        Check(stream.Length<=1048576,"配对文件过大");
        var signed=JsonSerializer.Deserialize<Signed>(stream)!;
        var card=JsonSerializer.Deserialize<Card>(signed.Data)!;
        using var key=RSA.Create();
        Load(key,card.Key);
        Check(card.Version=="GBPair1"&&card.Role==(Desktop?"L":"D")&&card.Pair!=default&&
            key.VerifyData(signed.Data,signed.Signature,HashAlgorithmName.SHA256,RSASignaturePadding.Pss),"配对方向或签名错误");
        var fingerprint=Print(key);
        Check(fingerprint!=Fingerprint&&(!Ready||card.Key==Config.Peer)&&
            ((!Desktop&&!Ready&&card.Recipient==null)||(card.Pair==Config.Pair&&card.Recipient==Fingerprint)),"设备或配对不匹配");
        var projects=Desktop?Config.Projects:card.Projects;
        Check(projects.Count>=Config.Projects.Count&&JsonSerializer.Serialize(projects.Take(Config.Projects.Count))==
            JsonSerializer.Serialize(Config.Projects),"拒绝回退或更改已有授权");
        if(confirmed==null)return fingerprint;
        Check(confirmed==fingerprint,"公钥指纹不一致");
        var next=Config with{Pair=card.Pair,Peer=card.Key,Projects=projects};
        Service?.Dispose();
        try{
            Load(peer,card.Key);
            Service=Open(next);
            Save(next);
        }catch{
            Service?.Dispose();
            if(Ready)Service=Open(Config);
            throw;
        }
        return fingerprint;
    }
    Exchange Open(Settings cfg)=>new(Path.Combine(root,cfg.Role),new(cfg.Pair,cfg.Role,
        Testing&&cfg.Role=="L"?peer:local,Testing&&cfg.Role=="L"?local:peer),cfg.Projects.Select(p=>p.Rule).ToArray());
    public void Save(Settings settings)
    {
        File.WriteAllBytes(file+".tmp",JsonSerializer.SerializeToUtf8Bytes(settings));
        File.Move(file+".tmp",file,true);Config=settings;
    }
    public void Switch(string role)
    {
        Check(Testing);
        Service?.Dispose();
        var next=Config with{Role=role};
        try{Service=Open(next);Save(next);}
        catch{Service?.Dispose();Service=Open(Config);throw;}
    }
    public void Add(string name,string dir,string branches,string mapping)
    {
        var allowed=branches.Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
        Check(Desktop&&name.Length>0&&!Config.Projects.Any(p=>p.Name==name)&&allowed.Length>0&&
            allowed.All(Branch)&&allowed.Distinct(StringComparer.OrdinalIgnoreCase).Count()==allowed.Length,"检查项目名称及分支列表");
        var routes=mapping.Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries).Select(t=>{
            var parts=t.Split('>',StringSplitOptions.TrimEntries);
            Check(parts.Length<=2&&parts.All(allowed.Contains)&&!new[]{"main","master","develop"}.Contains(parts.Last(),StringComparer.OrdinalIgnoreCase),"映射必须属于下发分支且目标不能受保护");
            return new Route(parts[0],parts.Last());
        }).ToArray();
        var project=new Project(name,new(Guid.NewGuid(),1,allowed,routes));
        var next=Config with{Projects=[..Config.Projects,project]};
        Service.Dispose();
        try{
            Service=Open(next);
            Service.AttachUpstream(project.Id,dir,allowed);
            Save(next);
        }catch{
            Service.Dispose();Service=Open(Config);throw;
        }
    }
    public string Name(Guid id)=>Config.Projects.FirstOrDefault(p=>p.Id==id)?.Name??id.ToString("N")[..8];
    public void Dispose(){Service?.Dispose();local.Dispose();peer.Dispose();guard.Dispose();}
}

