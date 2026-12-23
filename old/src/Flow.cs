using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using System.Text;

[JsonSerializable(typeof(Config))]
[JsonSerializable(typeof(Session))]
[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
partial class BridgeJson : JsonSerializerContext { }

record Job(string Name)
{
    [JsonIgnore] public string? LocalDetail {get;set;}
    [JsonIgnore] public bool RetryLocal => Failed && Status.StartsWith(Git.LocalStage,StringComparison.Ordinal);
    public Plan? Plan { get; set; }
    public bool Done { get; set; }
    public bool Failed { get; set; }
    public string Status { get; set; } = "等待处理";
}
class Session
{
    public string Batch { get; set; } = Guid.NewGuid().ToString("N");
    public string Role { get; set; } = "Desktop";
    public string Phase { get; set; } = "Ready";
    public string Fingerprint { get; set; } = "";
    public List<Job> Jobs { get; set; } = [];
    public bool Restored { get; set; }
    public bool Closed { get; set; }
    public bool Started { get; set; }
    public string? AdapterId { get; set; }
}
class Flow
{
    public static string State => Path.Combine(Environment.CurrentDirectory, "state");
    static string SessionFile => Path.Combine(State, "desktop-session.json");
    static string Backup => Path.Combine(State, "adapter.json");
    public static string LogDir => Path.GetFullPath("logs");
    static string RoleFile => Path.Combine(State, "role.txt");
    static string Hash() => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes("config.psd1")));
    public Config Config = null!;
    public Session S = new();
    public string Phase => S.Phase;
    public bool Desktop => S.Role == "Desktop";
    public bool Saved => File.Exists(Backup);
    public string DefaultAdapter => Desktop ? Config.Adapter.Desktop : Config.Adapter.Laptop;
    string AdapterFile => Path.Combine(State, $"nic-{S.Role}.txt");
    public string? OverrideId => File.Exists(AdapterFile) ? File.ReadAllText(AdapterFile).Trim() : null;
    public WiredNic[] Wired => Config.Wired ?? [];
    public WiredNic? Selected {
        get {
            var id = S.AdapterId ?? OverrideId;
            return Wired.FirstOrDefault(x => id != null ? x.Id.Equals(id,StringComparison.OrdinalIgnoreCase) : x.Name.Equals(DefaultAdapter,StringComparison.OrdinalIgnoreCase));
        }
    }
    public string Adapter => Selected?.Name ?? DefaultAdapter;
    public void Pick(WiredNic? nic)
    {
        if(HasSession)throw new Exception("同步期间不能更换网卡");
        if(nic == null)File.Delete(AdapterFile);
        else {
            if(!Wired.Contains(nic)||!Guid.TryParse(nic.Id,out _))throw new Exception("请选择本机物理有线网卡");
            File.WriteAllText(AdapterFile,nic.Id);
        }
        Notice="";
    }
    public string Exchange => TestExchange ?? (Desktop ? Path.Combine(State, "exchange-" + S.Batch) : @"\\" + Config.DirectIP.Desktop + @"\" + Config.SmbShareName);
    public string Notice = "";
    public Dictionary<string,string> Diagnostics {get;}=new();
    public void Probe(string name,bool interactive)
    {
        if(!Desktop||Phase is not ("Ready" or "Export")||Hash()!=S.Fingerprint)
            throw new Exception("配置或阶段已变化，请结束本轮并重新读取配置。");
        var repo=Config.Repos.Single(r=>r.Name==name);
        Note(name+" · "+(interactive?"等待 Git 的 HTTPS 登录窗口":"正在测试默认分支读取"));
        try{
            Git.Probe(repo,interactive);
            Diagnostics[name]="读取成功 · "+repo.DefaultBranch+" 可见。此检查不传输对象，不验证本地写入。";
        }catch(Exception e){Diagnostics[name]="读取失败 · "+Clean(e.Message);}
        Note(name+" · "+Diagnostics[name]);
    }
    public bool HasSession => File.Exists(SessionFile);
    public Action<string> Report = _ => { };
    public Action<string>? Simulate { get; init; }
    public string? TestExchange { get; init; }
    public string[] Selection = [];
    public string[] Log => history.TakeLast(6).Reverse().ToArray();
    readonly List<string> history = [];
    public static string Clean(string s) => Regex.Replace(s, @"(?i)(?:[a-z]+://\S+|(?:password|token|secret)\s*[=:]\s*\S+)", "[已隐藏]").Replace('\r', ' ').Replace('\n', ' ');
    void Note(string s)
    {
        string line = DateTime.Now.ToString("HH:mm:ss") + "    " + Clean(s);
        history.Add(line);
        if (history.Count > 100) history.RemoveAt(0);
        Report(line);
        try { Directory.CreateDirectory(LogDir); File.AppendAllText(Path.Combine(LogDir, $"bridge-{DateTime.Today:yyyyMMdd}.log"), line + Environment.NewLine); }
        catch (IOException) { Notice = "无法写入日志"; }
    }
    static readonly string Ps = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
    ProcessStartInfo Command(string action)
    {
        var p = new ProcessStartInfo(Ps) { UseShellExecute = action != "Config", CreateNoWindow = true, WorkingDirectory = Environment.CurrentDirectory };
        foreach (string a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Path.GetFullPath("scripts/Bridge.ps1"), "-Action", action, "-Role", S.Role, "-Batch", S.Batch }) p.ArgumentList.Add(a);
        if (action is "Backup" or "Direct" && S.AdapterId != null) {
            p.ArgumentList.Add("-AdapterId");
            p.ArgumentList.Add(Guid.Parse(S.AdapterId).ToString("D"));
        }
        return p;
    }
    public void Initialize()
    {
        Directory.CreateDirectory(State);
        if (HasSession) S = JsonSerializer.Deserialize(File.ReadAllText(SessionFile), BridgeJson.Default.Session) ?? throw new Exception("会话文件无效");
        else if (Saved)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Backup));
            var a = doc.RootElement;
            S = new() { Batch = a.GetProperty("Batch").GetString()!, Role = a.GetProperty("Role").GetString()!, Phase = "Recovery", Started = true };
            Save();
        }
        else if (File.Exists(RoleFile) && File.ReadAllText(RoleFile) == "Laptop") S.Role = "Laptop";
        if (!Regex.IsMatch(S.Batch, "^[a-f0-9]{32}$") || S.Role is not ("Desktop" or "Laptop")) throw new Exception("无效会话，请核查 state");
        if (Saved && Phase is "Ready" or "Backup" or "Direct" or "Connecting") Set("Recovery");
        if (Phase == "Restoring" && !Saved) { S.Restored = true; Set(Desktop && S.Started ? "Review" : "End"); }
        if (Saved && Phase == "Waiting") Notice = "上次共享可能仍然开放，请先确认笔记本已结束。";
        if (HasSession && !Saved && Phase is "Waiting" or "Connect" or "Fetch" or "Deliver" or "Recovery" or "Restore" or "Direct")
        {
            S.Phase = "Blocked"; Notice = "网络备份缺失，请人工核对网卡及共享，保留了会话。";
        }
        ReadConfig();
    }
    public void ReadConfig()
    {
        Diagnostics.Clear();
        string hash = Hash();
        var p = Command("Config");
        p.RedirectStandardOutput = p.RedirectStandardError = true;
        p.StandardOutputEncoding = p.StandardErrorEncoding = Encoding.UTF8;
        using var proc = Process.Start(p)!;
        var error = proc.StandardError.ReadToEndAsync();
        var text = proc.StandardOutput.ReadToEnd();
        proc.WaitForExit();
        if (proc.ExitCode != 0) throw new Exception(Clean(error.Result));
        Config = JsonSerializer.Deserialize(text, BridgeJson.Default.Config)!;
        if (Config.Repos.Select(r => r.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Config.Repos.Length ||
           Config.Repos.Select(r => Path.GetFullPath(r.Hub)).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Config.Repos.Length ||
           Config.Repos.Select(r => Path.GetFullPath(r.LaptopWork)).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Config.Repos.Length)
            throw new Exception("存在重复仓库名称或目录");
        if (!HasSession) { S.Fingerprint = hash; Selection = Config.Repos.Select(r => r.Name).ToArray(); }
        if (hash != S.Fingerprint && HasSession) Notice = "配置有变动，恢复网络后请还原本轮配置。";
        Note(Git.Run("", "--version") + "    ·    已读取 " + Config.Repos.Length + " 个仓库");
    }
    public void Role(bool desktop)
    {
        if (HasSession) return;
        Diagnostics.Clear();
        S = new() { Role = desktop ? "Desktop" : "Laptop", Fingerprint = S.Fingerprint };
        File.WriteAllText(RoleFile, S.Role);
        Notice = "";
    }
    void Save()
    {
        File.WriteAllText(SessionFile + ".tmp", JsonSerializer.Serialize(S, BridgeJson.Default.Session));
        File.Move(SessionFile + ".tmp", SessionFile, true);
    }
    void Set(string phase) { S.Phase = phase; Save(); }
    public string Network()
    {
        if (Config == null) return "无法读取配置";
        if (!IsPhysical) return (OverrideId!=null?"已选网卡不可用":DefaultAdapter+" 不匹配")+"，请选择物理有线网卡";
        var n = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(x => x.Name.Equals(Adapter, StringComparison.OrdinalIgnoreCase));
        return n == null ? Adapter + "  ·  未找到" : Adapter + "  ·  " + (n.OperationalStatus == OperationalStatus.Up ? "已连接" : "未连接") + "   " + string.Join(" ", n.GetIPProperties().UnicastAddresses.Where(x => x.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork).Select(x => x.Address));
    }
    public bool IsPhysical => Selected != null;
    void Admin(string action)
    {
        Note("请求系统操作  ·  " + action);
        if (Simulate != null) { Simulate(action); return; }
        var p = Command(action); p.Verb = "runas"; p.WindowStyle = ProcessWindowStyle.Hidden;
        var error = Path.Combine(State, S.Batch + ".error");
        if (File.Exists(error)) File.Delete(error);
        using var proc = Process.Start(p)!;
        proc.WaitForExit();
        if (proc.ExitCode != 0) throw new Exception(File.Exists(error) ? Clean(File.ReadAllText(error)) : "系统操作未完成，请检查权限");
    }
    public void Reset()
    {
        if (Saved || Phase == "Blocked") throw new Exception("请先处理网络备份");
        if (HasSession) File.Move(SessionFile, Path.Combine(State, "result-" + S.Batch + ".json"), true);
        S = new() { Role = S.Role }; Notice = "";
        ReadConfig();
    }
    public void Abort()
    {
        if (Saved)
        {
            if (Desktop && S.Started) { Admin("CloseShare"); S.Closed = true; }
            Set("Restore");
        }
        else Reset();
    }
    public void Recover()
    {
        if (!Saved) throw new Exception("未找到备份，不修改网络");
        if (Desktop && !S.Closed && S.Started) { Admin("CloseShare"); S.Closed = true; Set("Restore"); return; }
        Set("Restoring");
        Admin("Restore");
        if (Saved) throw new Exception("备份仍在，恢复尚未确认");
        S.Restored = true;
        Note("网卡配置已恢复，网络可用性需单独确认");
        Set(Desktop && S.Started && S.Jobs.Count > 0 ? "Review" : "End");
    }
    void Each(CancellationToken token, Func<Job, Repo, string> work)
    {
        foreach (var j in S.Jobs.Where(j => !j.Done))
        {
            token.ThrowIfCancellationRequested();
            var r = Config.Repos.Single(x => x.Name == j.Name);
            j.LocalDetail=null;
            Note((j.RetryLocal?"仅重试本地交换  ·  ":"正在处理  ·  ") + r.Name);
            try { j.Status = work(j, r); j.Failed = false; }
            catch (Exception e) {
                j.Status = Clean(e.Message);
                j.Failed = true;
                if(j.RetryLocal && e.InnerException is Git.GitFailure git)j.LocalDetail=git.LocalDetail;
            }
            Note(r.Name + "    " + j.Status);
            Save();
        }
    }
    public void Next(CancellationToken token)
    {
        Notice = "";
        if (Phase is "Restore" or "Recovery" or "Restoring") { Recover(); return; }
        if (Phase == "Waiting") { Admin("CloseShare"); S.Closed = true; Set("Restore"); return; }
        if (Phase == "End") { Reset(); return; }
        if (Config == null || Hash() != S.Fingerprint) throw new Exception("配置已变动，请重新检查或恢复原配置");
        if (Phase == "Ready")
        {
            if (Selection.Length == 0) throw new Exception("请至少选择一个仓库");
            if (Saved || Directory.GetFiles(State, "*-netconfig.json").Length != 0) throw new Exception("检测到遗留网络备份，先使用对应版本恢复");
            if (Simulate == null && !IsPhysical) throw new Exception("请先选择本机实际接线的物理有线网卡");
            S.AdapterId=Selected?.Id;
            S.Jobs = Selection.Select(x => new Job(x)).ToList();
            Set("Check");
        }
        if (Phase == "Check")
        {
            Each(token, (j, r) => Desktop ? Directory.Exists(r.Hub) ? "将更新中转镜像" : "将初始化中转镜像" : Git.Inspect(r));
            if (S.Jobs.Any(j => j.Failed)) { Notice = "预检未通过，可返回后取消勾选异常仓库。"; return; }
            Set(Desktop ? "Export" : "Backup"); return;
        }
        if (Phase == "Export")
        {
            Diagnostics.Clear();
            Directory.CreateDirectory(Path.Combine(Exchange, "inbox"));
            Each(token, (j, r) => { Git.Export(r, Exchange, j.RetryLocal); j.Done = true; return "已核对所有镜像分支"; });
            if (S.Jobs.All(j => j.Done)) { foreach (var j in S.Jobs) j.Done = false; Set("Backup"); }
            return;
        }
        if (Phase == "Backup")
        {
            if (Saved) { Set("Recovery"); return; }
            Admin("Backup");
            if (!Saved) throw new Exception("备份文件缺失，停止切换");
            Note("网络备份已校验");
            Set("Direct"); return;
        }
        if (Phase == "Direct")
        {
            S.Started = true; Set("Recovery");
            Admin("Direct"); Set(Desktop ? "Waiting" : "Fetch"); return;
        }
        if (!Desktop && Phase is "Fetch" or "Deliver")
        {
            if (Simulate == null) Connect();
            if (Phase == "Fetch")
            {
                Each(token, (j, r) => { j.Plan = null; j.Plan = Git.Fetch(Config, r, Exchange); return j.Plan.Describe; });
                if (S.Jobs.Any(j => j.Plan != null)) Set("Deliver");
                return;
            }
            Each(token, (j, r) =>
            {
                if (j.Plan == null) throw new Exception("需重新获取计划");
                var result = Git.Deliver(Config, r, Exchange, j.Plan); j.Done = true; return result;
            });
            if (S.Jobs.All(j => j.Done)) Set("Restore");
            return;
        }
        if (Desktop && Phase == "Review")
        {
            Each(token, (j, r) =>
            {
                j.Plan = null;
                j.Plan = Git.Receive(Config, r, Exchange, S.Batch);
                j.Done = j.Plan == null;
                return j.Plan == null ? "本轮无交接" : j.Plan.Branch + " → " + j.Plan.Target + "    " + j.Plan.Head[..8] + "    待确认";
            });
            if (S.Jobs.All(j => j.Done)) Set("End");
            else if (S.Jobs.Any(j => !j.Done && j.Plan != null)) Set("Upload");
            return;
        }
        if (Desktop && Phase == "Upload")
        {
            Each(token, (j, r) =>
            {
                if (j.Plan == null) throw new Exception("请重新获取计划");
                Git.Upload(Config, r, j.Plan, S.Batch); j.Done = true;
                return "服务器已核验  " + j.Plan.Head[..8];
            });
            if (S.Jobs.All(j => j.Done)) Set("End");
        }
    }
    public void Replan() => Set(Desktop ? "Review" : "Fetch");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Resource { public int Scope, Type, Display, Usage; public string? Local, Remote, Comment, Provider; }
    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    static extern int WNetAddConnection3W(IntPtr owner, ref Resource resource, string? password, string? user, int flags);
    void Connect()
    {
        if (!Directory.Exists(Exchange))
        {
            var resource = new Resource { Type = 1, Remote = Exchange };
            int rc = WNetAddConnection3W(IntPtr.Zero, ref resource, null, Config.DirectIP.Desktop + @"\" + Config.SmbUser, 0x18);
            if (rc != 0) throw new Exception("SMB 登录未完成，系统错误 " + rc + "。请检查共享与现有连接。");
        }
        if (!Directory.Exists(Path.Combine(Exchange, "inbox"))) throw new Exception("未找到新版交接目录，请确认台式机已就绪");
    }
}



