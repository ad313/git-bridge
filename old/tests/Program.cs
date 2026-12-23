using static Git;
Environment.SetEnvironmentVariable("GIT_CONFIG_NOSYSTEM", "1");
Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", "NUL");
var root = Directory.CreateTempSubdirectory("GitBridge-Test-").FullName;
static void Check(bool ok, string s) { if (!ok) throw new Exception(s); Console.WriteLine("OK " + s); }
static void Deny(Action action, string name) { try { action(); } catch { Check(true, name); return; } throw new Exception(name); }
void Commit(string path, string name)
{
    File.WriteAllText(Path.Combine(path, name), name);
    Run(path, "add", "--", name);
    Run(path, "-c", "user.name=test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false", "commit", "-m", name);
}
try
{
    if(args.Contains("--fetch-only")){
        foreach(var pair in new[]{
            ("fatal: Authentication failed for 'https://token:secret@git.local/p.git'","身份验证"),
            ("could not read Username: terminal prompts disabled","身份验证"),
            ("fatal: requested URL returned error: 403","权限"),
            ("fatal: requested URL returned error: 407","代理"),
            ("fatal: repository 'https://token:secret@git.local/p.git' not found","不可见"),
            ("SSL certificate problem: unable to get local issuer certificate","证书"),
            ("fatal: cannot lock ref 'refs/heads/server/main'","引用锁定"),
            ("error: RPC failed; curl 92","传输"),
            ("fatal: unknown https://token:secret@git.local/403.git","未识别")
        }){
            var reason=Git.Explain(pair.Item1,"fetch");
            Check(reason.Contains(pair.Item2)&&!reason.Contains("secret"),"错误分类与脱敏 "+pair.Item2);
        }
        var source=Path.Combine(root,"source");
        Run("","init","-b","main",source);
        Commit(source,"file");
        var repo=new Repo("demo",source,"main","",false,Path.Combine(root,"hub.git"),"");
        Git.Probe(repo,false);
        Check(!Directory.Exists(repo.Hub),"只读测试不创建 Hub");
        Deny(()=>Git.Probe(repo with{DefaultBranch="absent"},false),"默认分支不存在");
        Deny(()=>Git.Probe(repo with{ServerUrl="https://git.example.com/team/repo.git"},false),"拦截样例地址");
        string Failure(Action action){try{action();}catch(Exception ex){return ex.Message;}return "";}
        var msg=Failure(()=>Git.Mirror(repo with{ServerUrl=Path.Combine(root,"absent")}));
        Check(msg.Contains("服务器 → 本地 Hub")&&msg.Contains("128"),"远端 fetch 128");
        var dest=Path.Combine(root,"含空格 exchange (本地)");
        Run(source,"branch","feature/nested");
        Run("","init","--bare",Path.Combine(dest,"demo.git"));
        Run(Path.Combine(dest,"demo.git"),"config","protocol.file.allow","never");
        msg=Failure(()=>Git.Export(repo,dest));
        Check(msg.Contains("本地 Hub → 交换目录")&&msg.Contains("128"),"本地 fetch 128");
        Run(Path.Combine(dest,"demo.git"),"config","--unset","protocol.file.allow");
        Run(repo.Hub,"update-ref","refs/heads/incoming/private/test",Run(source,"rev-parse","HEAD"));
        var previous = new Job("demo"){Failed=true,Status="本地 Hub → 交换目录 · Git fetch (128) 未识别的 Git 错误"};
        Check(previous.RetryLocal,"识别 Preview 3 遗留的本地失败");
        Git.Export(repo with{ServerUrl=Path.Combine(root,"offline")},dest,previous.RetryLocal);
        Check(!Directory.EnumerateFiles(dest,"*.bundle",SearchOption.AllDirectories).Any(),"交换镜像包已清理");
        Check(Run(Path.Combine(dest,"demo.git"),"for-each-ref","--format=%(refname)")=="refs/heads/server/feature/nested\nrefs/heads/server/main","仅复制服务器分支，排除内部引用");
        Check(!Git.LocalDiagnostic("fatal: https://user:pass@example.com/abc\nerror: password=123456").Contains("pass"),"本地详情脱敏");
        Check(Run(source,"rev-parse","HEAD")==Run(Path.Combine(dest,"demo.git"),"rev-parse","server/main"),"解除测试故障后镜像 ID 一致");
        return;
    }
    var cwd=Environment.CurrentDirectory;
    try {
        Environment.CurrentDirectory=root;
        Directory.CreateDirectory(Flow.State);
        var nic=new WiredNic(Guid.NewGuid().ToString("D"),"以太网 2","Physical Ethernet","Up");
        var flow=new Flow{Config=new Config("test",new("",""),new("以太网","以太网 2"),"","","",true,[],[],[nic])};
        Check(!flow.IsPhysical,"台式机旧别名未匹配");
        flow.Pick(nic);
        Check(flow.Adapter=="以太网 2"&&flow.IsPhysical,"台式机本机选择");
        flow.Role(false);
        Check(flow.OverrideId==null&&flow.Selected==nic,"角色独立");
        flow.Role(true);
        Check(flow.OverrideId==nic.Id,"恢复角色选择");
        flow.Config=flow.Config with {Wired=[nic with {Name="有线网卡"}]};
        Check(flow.Adapter=="有线网卡","网卡改名按标识匹配");
        flow.Config=flow.Config with {Wired=[]};
        Check(!flow.IsPhysical,"网卡移除时禁止自动改选");
        flow.Pick(null);
        Check(flow.OverrideId==null,"恢复配置默认值");
        var session=new Session{AdapterId=nic.Id,Jobs=[new("sample"){Plan=new("dev","dev","abc","main","b","c",1,0,"test")}]};
        var json=System.Text.Json.JsonSerializer.Serialize(session,BridgeJson.Default.Session);
        var restored=System.Text.Json.JsonSerializer.Deserialize(json,BridgeJson.Default.Session)!;
        Check(session.AdapterId==restored.AdapterId&&restored.Jobs.Single().Plan==session.Jobs.Single().Plan,"AOT 会话与计划序列化");
    }finally{Environment.CurrentDirectory=cwd;}
    if(args.Contains("--adapter-only"))return;
    var server = Path.Combine(root, "server.git");
    var w = Path.Combine(root, "work");
    var other = Path.Combine(root, "other");
    var share = Path.Combine(root, "exchange");
    var inbox = Directory.CreateDirectory(Path.Combine(share, "inbox")).FullName;
    Run("", "init", "--bare", "-b", "main", server);
    Run("", "clone", server, other);
    Commit(other, "初始文件"); Run(other, "push", "origin", "main");
    var r = new Repo("demo", server, "main", "", false, Path.Combine(root, "hub.git"), w, "demo", "demo@example.invalid");
    var c = new Config("alice", new("", ""), new("", ""), "", "", "", true, ["main"], [r]);
    Export(r, share);
    var first = Fetch(c, r, share);
    Check(first.Protected && Deliver(c, r, share, first).Contains("保护"), "保护分支");
    Run(w, "switch", "-c", "dev-test");
    Commit(w, "提交一");
    var p = Preview(c, r);
    File.WriteAllText(Path.Combine(w, "dirty"), "x");
    Deny(() => Deliver(c, r, share, p), "未提交修改");
    File.Delete(Path.Combine(w, "dirty"));
    Commit(w, "提交二");
    Deny(() => Deliver(c, r, share, p), "预览过期");
    Deliver(c, r, share, Preview(c, r));
    Deny(() => Deliver(c, r, share, Preview(c, r)), "禁止覆盖交接文件");
    var upload = Receive(c, r, share, "one")!;
    Upload(c, r, upload, "one"); Upload(c, r, upload, "one");
    Check(Run(server, "rev-parse", "dev-test") == Run(w, "rev-parse", "HEAD"), "同名分支交接、上传与幂等重试");
    File.Delete(Path.Combine(inbox, "demo.bundle"));
    Check(Receive(c, r, share, "two") == null, "无交接不重发");
    r = r with { ServerPrefix = "feature", ServerIncludeUser = true };
    Run(w, "switch", "-c", "login", "main");
    Commit(w, "login");
    Export(r, share);
    Deliver(c, r, share, Fetch(c, r, share));
    var plan = Receive(c, r, share, "two")!;
    Check(plan.Target == "feature/alice/login", "目标映射");
    Upload(c, r, plan, "two");
    File.Delete(Path.Combine(inbox, "demo.bundle"));
    Run(other, "fetch", "origin"); Run(other, "switch", "--track", "origin/feature/alice/login");
    Commit(other, "other"); Run(other, "push");
    Commit(w, "mine");
    Export(r, share);
    var divergent = Fetch(c, r, share);
    Check(divergent.Behind == 1 && divergent.Ahead == 1 && divergent.Base == plan.Target, "分叉基准");
    Deliver(c, r, share, divergent);
    var next = Receive(c, r, share, "three")!;
    Commit(other, "unexpected"); Run(other, "push");
    Deny(() => Upload(c, r, next, "three"), "预览后远端变化拒绝上传");
    Check(Run(server, "rev-parse", plan.Target) == Run(other, "rev-parse", "HEAD"), "远端提交保留");
    SessionTests.Run(root, r, Check);
}
catch (Exception e) { Console.Error.WriteLine(e); Environment.ExitCode = 1; }
finally
{
    if (Path.GetDirectoryName(root) == Path.TrimEndingDirectorySeparator(Path.GetTempPath()) && Path.GetFileName(root).StartsWith("GitBridge-Test-"))
    {
        foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(root, true);
        Console.WriteLine("Clean " + !Directory.Exists(root));
    }
}


