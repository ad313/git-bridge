using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Win32;
[assembly:System.Runtime.Versioning.SupportedOSPlatform("windows")]

[JsonSerializable(typeof(Link))]
partial class LinkJson:JsonSerializerContext {}
record Link(string Id,bool Client,string Adapter,string Server,string Laptop,string Share,string Account,
    string Machine,string Owner,bool Dhcp,string Addresses,string Gateways,string Dns,string Phase)
{
    [JsonIgnore] public string Local=>Client?Laptop:Server;
    [JsonIgnore] public string Root=>Path.Combine(Store.Home,"sessions",Id);
    [JsonIgnore] public string Remote=>@"\\"+Server+@"\"+Share;
    [JsonIgnore] public string Tag=>"GitBridge-"+Id;
    public static string FilePath=>Path.Combine(Store.Home,"direct-session.json");
    public static Link? Load(){
        if(!File.Exists(FilePath))return null;
        var link=JsonSerializer.Deserialize(File.ReadAllText(FilePath),LinkJson.Default.Link)??throw new Exception("网络恢复记录损坏");
        link.Validate();
        return link;
    }
    public Link Save(string phase){
        var next=this with{Phase=phase};
        Store.Write(FilePath,JsonSerializer.Serialize(next,LinkJson.Default.Link));
        if(next!=Load())throw new Exception("网络备份校验失败");
        return next;
    }
    public void Validate(){
        if(!Regex.IsMatch(Id,@"\A[a-f0-9]{32}\z")||!Guid.TryParse(Adapter,out _)||Environment.MachineName!=Machine||
            WindowsIdentity.GetCurrent().User!.Value!=Owner||!Regex.IsMatch(Share,@"\A[\w-]{1,64}\z")||
            !Regex.IsMatch(Account,@"\A[\w-][\w.-]{0,19}\z"))throw new Exception("请使用原 Windows 用户，检查网卡、共享名称与专用本地账号");
        static bool Good(string ip){
            if(!IPAddress.TryParse(ip,out var a)||a.ToString()!=ip)return false;
            var b=a.GetAddressBytes();
            return b.Length==4&&b[3] is >0 and <255&&(b[0]==10||b[0]==172&&b[1] is >=16 and <=31||b[0]==192&&b[1]==168);
        }
        if(!Good(Server)||!Good(Laptop)||Server==Laptop||Server[..Server.LastIndexOf('.')]!=Laptop[..Laptop.LastIndexOf('.')])
            throw new Exception("请配置同一私有 /24 网段内两个不同地址");
    }
    public NetworkInterface Nic()=>Store.Nics().SingleOrDefault(n=>n.Id==Adapter)??throw new Exception("请连接并选择原物理有线网卡");
    public static Link Prepare(Config c,bool client,Repo[] selected){
        using var gate=new Mutex(false,"GitBridge-Prepare-"+WindowsIdentity.GetCurrent().User!.Value);
        try{if(!gate.WaitOne(0))throw new Exception("另一实例正在准备直连");}catch(AbandonedMutexException){}
        try{return PrepareExclusive(c,client,selected);}finally{gate.ReleaseMutex();}
    }
    static Link PrepareExclusive(Config c,bool client,Repo[] selected){
        if(File.Exists(FilePath))throw new Exception("请先恢复上一次直连");
        c.Validate();
        var n=Store.Nics().SingleOrDefault(n=>n.Id==c.Adapter)??throw new Exception("请先保存实际直连网卡");
        var ip=n.GetIPProperties();
        var l=new Link(Guid.NewGuid().ToString("N"),client,n.Id,c.ServerIP,c.ClientIP,c.Share,c.Account,
            Environment.MachineName,WindowsIdentity.GetCurrent().User!.Value,ip.GetIPv4Properties().IsDhcpEnabled,
            string.Join(",",ip.UnicastAddresses.Select(x=>x.Address+"/"+x.PrefixLength)),
            string.Join(",",ip.GatewayAddresses.Select(x=>x.Address)),string.Join(",",ip.DnsAddresses),"Prepared");
        l.Validate();
        if(!client){
            l.AccountSid();
            Transfer.Stage(c,l.Root,selected);
            l.Secure();
        }
        return l.Save("Prepared");
    }
    public SecurityIdentifier AccountSid(){
        var sid=(SecurityIdentifier)new NTAccount(Machine,Account).Translate(typeof(SecurityIdentifier));
        if(!sid.IsAccountSid()||sid.Value==Owner||sid.Value.EndsWith("-500")||sid.Value.EndsWith("-501"))throw new Exception("请使用独立的普通本地 SMB 账号");
        return sid;
    }
    void Secure(){
        var user=AccountSid();
        var acl=new DirectorySecurity();
        acl.SetAccessRuleProtection(true,false);
        void Grant(SecurityIdentifier sid,FileSystemRights rights)=>acl.AddAccessRule(new FileSystemAccessRule(sid,rights,
            InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
        Grant(new SecurityIdentifier(Owner),FileSystemRights.FullControl);
        Grant(new SecurityIdentifier("S-1-5-18"),FileSystemRights.FullControl);
        Grant(new SecurityIdentifier("S-1-5-32-544"),FileSystemRights.FullControl);
        Grant(user,FileSystemRights.ReadAndExecute);
        new DirectoryInfo(Root).SetAccessControl(acl);
        foreach(var item in Transfer.Read(Root).Items){
            var dir=new DirectoryInfo(Path.Combine(Root,item.Batch,"inbox"));
            var inbox=dir.GetAccessControl();
            inbox.AddAccessRule(new FileSystemAccessRule(user,FileSystemRights.Modify,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
            dir.SetAccessControl(inbox);
        }
    }
    public static void Admin(bool start){
        var link=Load()!;
        using var ready=new EventWaitHandle(false,EventResetMode.ManualReset,link.Tag+"-ready");
        using var stop=new EventWaitHandle(false,EventResetMode.ManualReset,link.Tag+"-stop");
        var p=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=true,Verb="runas",WindowStyle=ProcessWindowStyle.Hidden};
        p.ArgumentList.Add(start?"--direct-start":"--direct-clean");
        p.ArgumentList.Add(Environment.ProcessId.ToString());
        using var child=Process.Start(p)??throw new Exception("未启动管理员操作");
        if(start){
            var elapsed=Stopwatch.StartNew();
            while(!child.HasExited){
                if(ready.WaitOne(250)&&Native.Marked(link))return;
                if(elapsed.Elapsed>TimeSpan.FromSeconds(60)){stop.Set();throw new Exception("直连准备超时，请检查系统提示并执行恢复");}
            }
        }else child.WaitForExit();
        if(child.ExitCode!=0||start)throw new Exception("直连系统操作未完成，请检查管理员提示并恢复网络");
    }
    public Config Connect(Config cfg){
        if(!Client)return cfg;
        if(Phase=="Active"){
            if(Smb.Existing(Remote))throw new Exception("已存在到该共享的连接，请先手动断开原连接");
            Smb.Connect(Remote,Server+@"\"+Account);
            try{Save("Connected");}catch{Smb.Disconnect(Remote);throw;}
        }
        return Transfer.Download(cfg,Remote,Root);
    }
    public string Finish(){
        string note="";
        if(Phase!="Prepared"){
            if(Client&&Phase=="Connected")Smb.Disconnect(Remote);
            if(Phase!="Closed"){
                try{
                    using var stop=EventWaitHandle.OpenExisting(Tag+"-stop");
                    stop.Set();
                    if(!SpinWait.SpinUntil(()=>!Native.Marked(this),TimeSpan.FromSeconds(15)))Admin(false);
                }catch(Exception e)when(e is WaitHandleCannotBeOpenedException or UnauthorizedAccessException){if(Native.Marked(this))Admin(false);}
                if(Native.Marked(this))throw new Exception("系统仍有未恢复项");
                Save("Closed");
            }
            if(!Client)Transfer.Collect(Root,Store.Read());
            var ip=Nic().GetIPProperties();
            if(ip.UnicastAddresses.Any(x=>x.Address.ToString()==Local)&&!Addresses.Split(',').Any(x=>x.StartsWith(Local+"/",StringComparison.Ordinal)))
                throw new Exception("原网卡仍有直连地址，请核对网卡和系统恢复提示。已保留记录。");
            var staticNow=string.Join(",",ip.UnicastAddresses.Where(x=>x.Address.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork).Select(x=>x.Address+"/"+x.PrefixLength));
            if(Dhcp!=ip.GetIPv4Properties().IsDhcpEnabled||!Dhcp&&
                (Addresses.Split(',').Where(x=>!x.Contains(':')).Any(x=>!staticNow.Split(',').Contains(x))||
                Gateways!=string.Join(",",ip.GatewayAddresses.Select(x=>x.Address))||Dns!=string.Join(",",ip.DnsAddresses)))
                note="原网络参数与快照有差异，请检查网卡，快照已保留。";
        }
        File.Move(FilePath,Path.Combine(Store.Home,Id+".finished.json"));
        return note;
    }
}
static class Smb
{
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct Resource{public int Scope,Type,Display,Usage;public string? Local,Remote,Comment,Provider;}
    [DllImport("mpr.dll",CharSet=CharSet.Unicode)]static extern int WNetAddConnection3W(IntPtr owner,ref Resource resource,string? password,string user,int flags);
    [DllImport("mpr.dll",CharSet=CharSet.Unicode)]static extern int WNetCancelConnection2W(string name,int flags,bool force);
    [DllImport("mpr.dll",CharSet=CharSet.Unicode)]static extern int WNetGetUserW(string name,IntPtr buffer,ref int size);
    public static bool Existing(string path){
        int n=512;var ptr=Marshal.AllocHGlobal(n*2);
        try{return WNetGetUserW(path,ptr,ref n) is 0 or 234;}
        finally{Marshal.FreeHGlobal(ptr);}
    }
    public static void Connect(string remote,string user){
        var resource=new Resource{Type=1,Remote=remote};
        var rc=WNetAddConnection3W(IntPtr.Zero,ref resource,null,user,8);
        if(rc!=0)throw new Win32Exception(rc);
    }
    public static void Disconnect(string remote){
        var rc=WNetCancelConnection2W(remote,0,false);
        if(rc!=0&&rc!=2250)throw new Win32Exception(rc);
    }
}
static class Native
{
    // Windows SDK MIB_UNICASTIPADDRESS_ROW, win-x64.
    [StructLayout(LayoutKind.Explicit,Size=80)]
    struct Row{
        [FieldOffset(0)]public ushort Family;
        [FieldOffset(4)]public uint Address;
        [FieldOffset(40)]public uint Index;
        [FieldOffset(44)]public int PrefixOrigin;
        [FieldOffset(48)]public int SuffixOrigin;
        [FieldOffset(60)]public byte Prefix;
        [FieldOffset(64)]public int Dad;
        [FieldOffset(72)]public long Created;
    }
    [DllImport("iphlpapi.dll")]static extern void InitializeUnicastIpAddressEntry(out Row row);
    [DllImport("iphlpapi.dll")]static extern int CreateUnicastIpAddressEntry(ref Row row);
    [DllImport("iphlpapi.dll")]static extern int GetUnicastIpAddressEntry(ref Row row);
    [DllImport("iphlpapi.dll")]static extern int DeleteUnicastIpAddressEntry(ref Row row);
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct ShareInfo{
        public string Name;public uint Type;public string Remark;public int Permissions,MaxUses,Current;
        public string Path;public string? Password;public int Reserved;public IntPtr Descriptor;
    }
    [DllImport("netapi32.dll",CharSet=CharSet.Unicode)]static extern int NetShareAdd(string? server,int level,ref ShareInfo info,out int error);
    [DllImport("netapi32.dll",CharSet=CharSet.Unicode)]static extern int NetShareGetInfo(string? server,string name,int level,out IntPtr result);
    [DllImport("netapi32.dll",CharSet=CharSet.Unicode)]static extern int NetShareDel(string? server,string name,int reserved);
    [DllImport("netapi32.dll")]static extern int NetApiBufferFree(IntPtr buffer);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode)]static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl,uint revision,out IntPtr result,out int size);
    [DllImport("kernel32.dll")]static extern IntPtr LocalFree(IntPtr ptr);
    static void Check(int code){if(code!=0)throw new Win32Exception(code);}
    static string Key(Link l)=>@"SOFTWARE\GitBridge\Direct\"+l.Id;
    public static bool Marked(Link l){using var key=Registry.LocalMachine.OpenSubKey(Key(l));return key!=null;}
    static Row Address(Link l){
        InitializeUnicastIpAddressEntry(out var row);
        row.Family=2;row.Index=(uint)l.Nic().GetIPProperties().GetIPv4Properties().Index;
        row.Address=BitConverter.ToUInt32(IPAddress.Parse(l.Local).GetAddressBytes());
        row.PrefixOrigin=1;row.SuffixOrigin=1;row.Prefix=24;
        return row;
    }
    internal static void VerifyNativeLayout(){
        InitializeUnicastIpAddressEntry(out var r);
        r.Family=2;r.Index=(uint)NetworkInterface.LoopbackInterfaceIndex;
        r.Address=BitConverter.ToUInt32(IPAddress.Loopback.GetAddressBytes());
        Check(GetUnicastIpAddressEntry(ref r));
        if(r.Prefix!=8||r.Dad!=4)throw new Exception("Windows IP Helper 地址结构校验失败");
    }
    static bool Exists(Link l){
        var code=NetShareGetInfo(null,l.Share,502,out var ptr);
        if(code==2310)return false;
        Check(code);
        try{
            var s=Marshal.PtrToStructure<ShareInfo>(ptr);
            if(s.Path!=l.Root||s.Remark!=l.Tag)throw new Exception("同名共享属于其他应用，未修改");
            return true;
        }finally{NetApiBufferFree(ptr);}
    }
    static void Open(Link l){
        var sid=l.AccountSid().Value;
        if(!ConvertStringSecurityDescriptorToSecurityDescriptorW($"D:P(A;;0x1301bf;;;{sid})",1,out var sd,out _))throw new Exception("无法生成共享访问规则");
        try{
            var info=new ShareInfo{Name=l.Share,Path=l.Root,Remark=l.Tag,Type=0x40000000,MaxUses=-1,Descriptor=sd};
            Check(NetShareAdd(null,502,ref info,out _));
        }finally{LocalFree(sd);}
        if(!Exists(l))throw new Exception("共享未创建");
    }

    static void Firewall(Link l,bool add){
        var p=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"netsh.exe")){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var a in new[]{"advfirewall","firewall",add?"add":"delete","rule","name="+l.Tag,"dir=in","protocol=TCP","localport=445","localip="+l.Server,"remoteip="+l.Laptop})p.ArgumentList.Add(a);
        if(add){p.ArgumentList.Add("action=allow");p.ArgumentList.Add("interfacetype=lan");}
        using var proc=Process.Start(p)!;
        var output=proc.StandardOutput.ReadToEndAsync();var error=proc.StandardError.ReadToEndAsync();
        proc.WaitForExit();
        if(proc.ExitCode!=0)throw new Exception("直连防火墙规则操作失败，请核对 "+l.Tag);
    }
    static void Isolated(Link l){
        if(l.Nic().OperationalStatus!=OperationalStatus.Up)throw new Exception("请接好直连线并等待网卡连接");
        if(NetworkInterface.GetAllNetworkInterfaces().Any(x=>x.Id!=l.Adapter&&x.OperationalStatus==OperationalStatus.Up&&
            x.NetworkInterfaceType!=NetworkInterfaceType.Loopback&&x.GetIPProperties().UnicastAddresses.Any()))
            throw new Exception("请先断开其他活动网络（含无线、VPN 和虚拟网卡），程序不会自行关闭它们");
    }
    static string Stamp(Link l)=>string.Join("|",l.Owner,l.Adapter,l.Share,l.Local,l.Server,l.Laptop,l.Client);
    static void Start(Link l){
        VerifyNativeLayout();
        Isolated(l);
        if(!l.Client){
            for(var d=new DirectoryInfo(l.Root);d!=null;d=d.Parent)
                if(!d.Exists||d.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new Exception("共享目录不可用或经过链接");
            if(Exists(l))throw new Exception("共享已存在");
        }
        var network=l.Local[..(l.Local.LastIndexOf('.')+1)];
        if(l.Nic().GetIPProperties().UnicastAddresses.Any(ip=>ip.Address.ToString().StartsWith(network,StringComparison.Ordinal)))throw new Exception("直连网段与现有地址冲突");
        var row=Address(l);
        if(Marked(l))throw new Exception("本轮已在运行");
        using var key=Registry.LocalMachine.CreateSubKey(Key(l));
        key.SetValue("Owner",Stamp(l));key.Flush();
        Check(CreateUnicastIpAddressEntry(ref row));
        Check(GetUnicastIpAddressEntry(ref row));
        key.SetValue("Created",row.Created,RegistryValueKind.QWord);key.Flush();
        for(int i=0;i<40&&row.Dad!=4;i++){
            if(row.Dad==2)throw new Exception("直连 IP 地址重复");
            Thread.Sleep(250);Check(GetUnicastIpAddressEntry(ref row));
        }
        if(row.Dad!=4)throw new Exception("直连地址未就绪");
        if(!l.Client){
            Firewall(l,true);
            key.SetValue("Rule",1);key.Flush();
            key.SetValue("Share",1);key.Flush();
            Open(l);
        }
    }
    static void Clean(Link l){
        using(var key=Registry.LocalMachine.OpenSubKey(Key(l),true)){
            if(key==null)return;
            if((string?)key.GetValue("Owner")!=Stamp(l))throw new Exception("网络备份归属不符");
            if(key.GetValue("Share")!=null){
                if(Exists(l)){Check(NetShareDel(null,l.Share,0));if(Exists(l))throw new Exception("共享仍然开放");}
                key.DeleteValue("Share");
            }
            if(key.GetValue("Rule")!=null){Firewall(l,false);key.DeleteValue("Rule");}
            if(key.GetValue("Created") is long created){
                var row=Address(l);
                var code=GetUnicastIpAddressEntry(ref row);
                if(code!=1168){
                    Check(code);
                    if(row.Created!=created||row.Prefix!=24)throw new Exception("地址归属发生变化，未移除");
                    Check(DeleteUnicastIpAddressEntry(ref row));
                    if(GetUnicastIpAddressEntry(ref row)!=1168)throw new Exception("临时 IP 未移除");
                }
            }
        }
        Registry.LocalMachine.DeleteSubKey(Key(l));
    }
    public static void Run(bool start,int pid){
        var l=Link.Load()??throw new Exception("找不到直连会话");
        using var gate=new Mutex(false,@"Global\GitBridge-"+l.Adapter);
        try{if(!gate.WaitOne(0))throw new Exception("网卡正在使用");}catch(AbandonedMutexException){}
        try{
            if(!start){Clean(l);return;}
            if(l.Phase!="Starting")throw new Exception("非直连准备阶段");
            using var owner=Process.GetProcessById(pid);
            if(owner.MainModule?.FileName!=Environment.ProcessPath)throw new Exception("请求来源不匹配");
            using var stop=new EventWaitHandle(false,EventResetMode.ManualReset,l.Tag+"-stop");
            using var ready=new EventWaitHandle(false,EventResetMode.ManualReset,l.Tag+"-ready");
            try{
                Start(l);ready.Set();
                while(!owner.HasExited&&!stop.WaitOne(1000))Isolated(l);
            }finally{Clean(l);}
        }finally{gate.ReleaseMutex();}
    }
}
