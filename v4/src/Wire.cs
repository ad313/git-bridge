using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
namespace Bridge;

public record Link(Guid Pair, string Local, RSA Signer, RSA Trusted)
{
    public string Remote => Local=="D" ? "L" : "D";
}
public record Head(string Branch,string Tip,string? Expected=null)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? Target {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? Base {get;init;}
}
public record Item(Guid Id,Guid Project,int Revision,Head[] Heads,string[] Requires,long Size,string Hash)
{
    [JsonIgnore] public string FileName => $"data/{Id:N}.bundle";
}
public record Message(string Kind,Guid Project,string Branch,string[] Oids,Guid Package=default,
    Guid Item=default,int Page=0,long Epoch=0,long Version=1,string? Anchor=null);
public record Manifest(Guid Package,Guid Pair,string From,string To,long Generation,long Sequence,
    DateTimeOffset Created,Item[] Items,Message[] Messages,int Schema=1,string Format="sha1");

public static class Wire
{
    public const long Limit=256L<<20;
    static readonly JsonSerializerOptions Options=new(){
        AllowDuplicateProperties=false, UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations=true, RespectRequiredConstructorParameters=true,MaxDepth=16};
    public static void Check(bool ok,string reason="Invalid GBX")
    {
        if(!ok) throw new InvalidDataException(reason);
    }
    public static string Digest(string path)
    {
        using var f=File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(f));
    }
    public static bool Oid(string s)=>Regex.IsMatch(s,@"\A[0-9a-f]{40}\z");
    public static bool Branch(string s)=> Regex.IsMatch(s,@"\A[A-Za-z0-9_-][A-Za-z0-9._/-]{0,150}\z")
        && !s.Contains("..") && s.Split('/').All(x=>x.Length>0&&!x.StartsWith('.')&&!x.EndsWith('.')&&!x.EndsWith(".lock"));
    static void Validate(Manifest m)
    {
        Check(m.Schema==1 && m.Format=="sha1" && m.Pair!=default && m.Package!=default &&
            m.Generation>0 && m.Sequence>0 && m.Items.Length<=64 && m.Messages.Length<=1024);
        Check(m.Items.DistinctBy(i=>i.Project).Count()==m.Items.Length &&
            m.Items.DistinctBy(i=>i.Id).Count()==m.Items.Length);
        foreach(var i in m.Items)
        {
            Check(i.Project!=default && i.Id!=default && i.Revision>0 && i.Size is >0 and <=Limit &&
                i.Heads.Length is >0 and <=64 && i.Heads.DistinctBy(h=>h.Branch.ToUpperInvariant()).Count()==i.Heads.Length);
            Check(i.Requires.All(Oid) && i.Heads.All(h=>Branch(h.Branch)&&Oid(h.Tip)&&
                ((h.Target==null&&h.Base==null)||(m.From=="L"&&h.Target!=null&&Branch(h.Target)&&h.Base!=null&&Oid(h.Base)&&h.Expected!=null))&&(h.Expected==null||Oid(h.Expected))));
        }
        foreach(var a in m.Messages)
            Check(a.Project!=default && Branch(a.Branch) && a.Oids.Length<=16 && a.Oids.All(Oid) &&
                a.Page is >=0 and <=100000 && a.Version>0 &&
                (a.Kind switch {
                    "have" or "more" => a.Oids.Length>0 && a.Anchor!=null && Oid(a.Anchor),
                    "next" => a.Page>0 && a.Oids.Length==1,
                    "received" or "missing" or "included" or "pushed" => a.Item!=default && a.Package!=default &&
                        a.Epoch>0 && (a.Kind=="missing" || a.Oids.Length==1),
                    _ => false }));
    }
    public static void Write(string file,Manifest m,RSA key,string dir)
    {
        Validate(m);
        using var stream=new FileStream(file,FileMode.CreateNew);
        using(var zip=new ZipArchive(stream,ZipArchiveMode.Create,true))
        {
            var json=JsonSerializer.SerializeToUtf8Bytes(m,Options);
            void Add(string name,byte[] bytes,CompressionLevel level=CompressionLevel.NoCompression)
            {
                using var output=zip.CreateEntry(name,level).Open();
                output.Write(bytes);
            }
            Add("manifest.json",json,CompressionLevel.Optimal);
            Add("manifest.sig",key.SignData(json,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1));
            foreach(var i in m.Items)
            {
                using var input=File.OpenRead(Path.Combine(dir,i.FileName));
                using var output=zip.CreateEntry(i.FileName,CompressionLevel.NoCompression).Open();
                input.CopyTo(output);
            }
        }
        stream.Flush(true);
    }
    public static Manifest Read(string file,Link link,string? dir=null,bool own=false)
    {
        using var f=File.OpenRead(file);
        Check(f.Length<=Limit);
        using var z=new ZipArchive(f,ZipArchiveMode.Read);
        Check(z.Entries.Count is >=2 and <=66 && z.Entries.Sum(e=>e.Length)<=Limit &&
            z.Entries.All(e=>((e.ExternalAttributes>>16)&0xf000) is 0 or 0x8000 &&
                (e.ExternalAttributes&0x400)==0));
        var entries=z.Entries.ToDictionary(e=>e.FullName,StringComparer.Ordinal);
        void Copy(string name,long max,Stream output)
        {
            Check(entries.Remove(name,out var e)&&e.Length<=max);
            using var s=e!.Open();
            var buf=new byte[65536]; long size=0;
            for(int n;(n=s.Read(buf))>0;){size+=n;Check(size<=e.Length);output.Write(buf,0,n);}
            Check(size==e.Length);
        }
        using var json=new MemoryStream(); using var sig=new MemoryStream();
        Copy("manifest.json",1<<20,json); Copy("manifest.sig",1024,sig);
        Check((own?link.Signer:link.Trusted).VerifyData(json.ToArray(),sig.ToArray(),HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1),"Signature");
        var m=JsonSerializer.Deserialize<Manifest>(json.ToArray(),Options)??throw new InvalidDataException();
        Validate(m);
        Check(m.Pair==link.Pair && m.From==(own?link.Local:link.Remote) && m.To==(own?link.Remote:link.Local),"Pair/direction");
        if(dir!=null) Directory.CreateDirectory(Path.Combine(dir,"data"));
        foreach(var i in m.Items)
        {
            using var hash=SHA256.Create();
            var path=dir==null?null:Path.Combine(dir,i.FileName);
            using Stream output=path==null?Stream.Null:new FileStream(path,FileMode.CreateNew);
            using var sink=new CryptoStream(output,hash,CryptoStreamMode.Write,true);
            Check(entries.TryGetValue(i.FileName,out var entry)&&entry.Length==i.Size);
            Copy(i.FileName,i.Size,sink);sink.FlushFinalBlock();
            Check(Convert.ToHexString(hash.Hash!)==i.Hash,"Digest");
        }
        Check(entries.Count==0,"Extra entry");
        return m;
    }
}
