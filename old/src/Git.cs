using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

record Pair(string Desktop, string Laptop);
record WiredNic(string Id,string Name,string Description,string Status);
record Config(string SyncUser, Pair DirectIP, Pair Adapter, string SmbShareName, string SmbUser,
    string HubRoot, bool AutoCloneLaptopRepos, string[] ProtectedBranches, Repo[] Repos, WiredNic[]? Wired = null);
record Repo(string Name, string ServerUrl, string DefaultBranch, string ServerPrefix, bool ServerIncludeUser,
    string Hub, string LaptopWork, string? GitUserName = null, string? GitUserEmail = null)
{
    public string Target(Config cfg, string branch) => string.Join("/", new[] { ServerPrefix, ServerIncludeUser ? cfg.SyncUser : "", branch }.Where(x => !string.IsNullOrEmpty(x)));
}
record Plan(string Branch, string Target, string Head, string Base, string BaseId, string RemoteId, int Ahead, int Behind, string Summary, bool Protected = false)
{
    public string Describe => $"{Branch}  →  {Target}     ↑ {Ahead}   ↓ {Behind}    ·    " +
        (Protected ? "保护分支，仅查看" : Ahead == 0 && Behind == 0 ? "已同步" : Ahead == 0 ? "可快进" : Behind > 0 ? "需变基后交接" : "待交接");
}
static class Git
{
    // Only emit known Git diagnostics. Server-provided stderr can contain secrets.
    internal static string Explain(string text, string command)
    {
        bool Has(params string[] keys) => keys.Any(s=>text.Contains(s,StringComparison.OrdinalIgnoreCase));
        bool Http(int code)=>Regex.IsMatch(text,$@"(?i)(?:error:|HTTP/\d(?:\.\d)?|code|status|returned|response)\s*{code}\b");
        if(Http(407)||Has("proxy authentication required"))return "代理认证失败（407），检查 Git 代理登录。";
        if(Has("could not resolve proxy"))return "无法解析代理（Could not resolve proxy），核对 Git 代理设置。";
        if(Has("could not resolve host","could not resolve hostname"))return "无法解析 Git 主机名，检查仓库地址及内网 DNS。";
        if(Has("certificate","schannel","ssl_connect","ssl problem","tls handshake","gnutls","SEC_E_","CERT_E_"))
            return "HTTPS 证书或 TLS 校验失败，检查服务器证书、公司 CA、系统时间及代理。";
        if(Http(403)||Has("access denied to this repository","not allowed to download"))return "服务器拒绝访问（403 或权限不足），核对当前账号与项目权限。";
        if(Http(401)||Has("authentication failed","terminal prompts disabled","could not read username","could not read password","basic: access denied","user cancelled","cancelled by user"))
            return "HTTPS 身份验证未完成，请用“HTTPS 登录验证”检查当前 Windows 账号的 Git 凭据。";
        if(Http(404)||Has("repository not found","project you were looking for") || Has("repository '")&&Has("not found"))
            return "仓库不可见（Repository not found），核对克隆地址和读取权限，私有仓库也可能返回 404。";
        if(Has("unable to update url base","redirect","text/html","not valid: is this a git repository"))
            return "返回网页或重定向，核对 HTTPS 克隆地址和公司单点登录要求。";
        if(Has("dubious ownership"))return "仓库所有者不匹配（dubious ownership），核对目录归属。";
        if(Has("filename too long","file name too long","path too long"))return "路径过长，请使用较短的本地安装路径。";
        if(Has("bad object","missing blob","missing tree","corrupt","not our ref","did not send all necessary objects"))return "Git 对象缺失或损坏，请保留仓库，检查本地对象完整性。";
        if(Has("multiple updates for ref","case-insensitive","case conflict"))return "分支名大小写或引用冲突，请检查服务器分支名。";
        if(Has("invalid refspec"))return "引用映射不合法，请核对 Git 版本和仓库配置。";
        if(Has("invalid path","invalid argument"))return "本地路径或参数无效，请核对仓库路径和分支名称。";
        if(Has("cannot spawn","cannot run git","unable to fork","cannot fork"))return "Git 无法启动本地子进程，请核对 Git 安装与应用运行权限。";
        if(Has("unable to create temporary file","unable to write","could not write"))return "Git 无法写入文件，请检查磁盘空间、目录权限及文件占用。";
        if(Has("cannot lock ref","unable to create")&&Has("ref",".lock"))return "本地引用锁定或分支路径冲突（cannot lock ref），检查其他 Git 进程和分支大小写。";
        if(Has("no space left","disk full"))return "磁盘空间不足，请检查中转目录和交换目录所在磁盘。";
        if(Has("permission denied (publickey)","host key verification failed"))return "SSH 身份或主机校验失败，核对 SSH 配置及地址重写。";
        if(Has("transport 'file' not allowed"))return "当前 Git 策略禁止本地文件传输，请核对仓库来源及组织策略。";
        if(Has("permission denied","insufficient permission","read-only file system","cannot open","unable to create"))
            return "文件访问失败，检查当前用户对本地仓库的读写权限及占用情况。";
        if(Has("does not appear to be a git repository","not a git repository"))return "Git 无法打开仓库，请检查源路径或克隆地址。";
        if(Has("couldn't find remote ref"))return "服务器没有该引用，请核对实际分支名及大小写。";
        if(Has("failed to connect","timed out","connection refused","connection reset"))return "Git 连接失败，请检查 Git 服务端口、内网路由与代理。";
        if(Has("early eof","rpc failed","index-pack failed","curl 18","curl 92"))return "Git 对象传输或解包中断，检查 HTTP 代理、磁盘空间和服务端日志。";
        if(Has("non-fast-forward","rejected"))return "服务器拒绝推送，检查是否分叉。";
        if(command=="rebase")return "请在工作区处理变基冲突，保留了现场。";
        var code=Regex.Match(text,@"(?i)\b(?:curl \d{1,3}|error: [45]\d\d|HTTP/[12](?:\.\d)? [45]\d\d)\b");
        return (code.Success?code.Value+"  ":"")+"未识别的 Git 错误，请查看本次失败阶段及 Git 详情。";
    }

    static void ValidateSource(Repo r)
    {
        var url=r.ServerUrl;
        if(url.Trim()!=url||url.Contains('\n')||url.StartsWith('-'))throw new Exception("ServerUrl 格式异常，请检查空格或换行。");
        if(Uri.TryCreate(url,UriKind.Absolute,out var uri)){
            if(Regex.IsMatch(uri.Host,@"(^|\.)example\.(com|org|net)$",RegexOptions.IgnoreCase))
                throw new Exception("仍使用示例 ServerUrl，请填写实际 Git 克隆地址。");
            if(uri.Scheme=="https" && (uri.UserInfo.Contains(':')||uri.Query!=""||uri.Fragment!=""))
                throw new Exception("请使用不含密码、查询参数和网页锚点的 HTTPS 克隆地址。");
        }
        CheckBranch(r.DefaultBranch);
    }
    public static void Probe(Repo r,bool interactive)
    {
        ValidateSource(r);
        var path=File.Exists(Path.Combine(r.Hub,"HEAD"))?r.Hub:"";
        if(interactive){
            if(!Uri.TryCreate(r.ServerUrl,UriKind.Absolute,out var url)||url.Scheme!="https"||url.UserInfo!="")
                throw new Exception("登录验证仅适用于不含用户信息的 HTTPS 克隆地址。");
            var info=new ProcessStartInfo("git.exe"){UseShellExecute=false,CreateNoWindow=false};
            if(path!=""){info.ArgumentList.Add("-C");info.ArgumentList.Add(path);}
            foreach(var a in new[]{"ls-remote","--exit-code","--refs","--",r.ServerUrl,Heads(r.DefaultBranch)})info.ArgumentList.Add(a);
            info.Environment["GIT_TERMINAL_PROMPT"]="1";
            using var child=Process.Start(info)??throw new Exception("Git 窗口启动失败");
            child.WaitForExit();
            if(child.ExitCode==0)return;
            if(child.ExitCode==2)throw new Exception("仓库可访问，未找到默认分支 "+r.DefaultBranch);
            throw new Exception($"交互验证未完成（{child.ExitCode}），请点击“测试读取”查看分类。");
        }
        var result=Run(path,"ls-remote","--refs","--",r.ServerUrl,Heads(r.DefaultBranch));
        if(string.IsNullOrWhiteSpace(result))throw new Exception("仓库可访问，未找到默认分支 "+r.DefaultBranch+"，请核对名称和大小写。");
    }
    public static string Run(string dir, params string[] args) => Exec(dir, false, args)!;
    static string? Exec(string dir, bool optional, params string[] args)
    {
        var info = new ProcessStartInfo("git.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        info.Environment["GIT_EDITOR"] = "true";
        info.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        if (dir != "") { info.ArgumentList.Add("-C"); info.ArgumentList.Add(dir); }
        foreach (var a in args) info.ArgumentList.Add(a);
        using var p = Process.Start(info) ?? throw new Exception("无法启动 Git");
        var output = p.StandardOutput.ReadToEndAsync();
        var err = p.StandardError.ReadToEndAsync();
        p.WaitForExit();
        if (p.ExitCode == 0) return output.Result.Trim();
        if (optional && p.ExitCode == 1) return null;
        string command=args[0]=="-c"?args[2]:args[0];
        throw new GitFailure($"Git {command} ({p.ExitCode})  {Explain(err.Result,command)}",err.Result);
    }
    static string Id(string dir, string name) => Exec(dir, true, "rev-parse", "--verify", "--quiet", name + "^{commit}") ?? "";
    static string Heads(string b) => "refs/heads/" + b;
    static void CheckBranch(string b)
    {
        if (b.StartsWith('-') || b.StartsWith("incoming/", StringComparison.OrdinalIgnoreCase) || b.StartsWith("server/", StringComparison.OrdinalIgnoreCase))
            throw new Exception("内部或无效分支");
        Run("", "check-ref-format", Heads(b));
    }
    static bool Protected(Config c, string b, string t) => c.ProtectedBranches.Any(p => p.Equals(b, StringComparison.OrdinalIgnoreCase) || p.Equals(t, StringComparison.OrdinalIgnoreCase));
    static void Init(string path, bool bare)
    {
        if (Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any())
        {
            if ((!bare && !Directory.Exists(Path.Combine(path, ".git"))) || Run(path, "rev-parse", "--is-bare-repository") != (bare ? "true" : "false"))
                throw new Exception("目录不是预期的独立 Git 仓库，已保留原文件");
            return;
        }
        Run("", "init", bare ? "--bare" : "--quiet", "--", path);
    }
    public static void Mirror(Repo r)
    {
        ValidateSource(r);
        try { Init(r.Hub, true); }
        catch(Exception ex){throw new Exception("初始化本地 Hub · "+ex.Message);}
        try {
            Run(r.Hub, "fetch", "--prune", "--no-tags", "--", r.ServerUrl, "+refs/heads/*:refs/heads/server/*");
            if (Id(r.Hub, Heads("server/" + r.DefaultBranch)) == "") throw new Exception("缺少服务器默认分支 "+r.DefaultBranch);
        }catch(Exception ex){throw new Exception("服务器 → 本地 Hub · "+ex.Message);}
    }
    internal sealed class GitFailure(string summary,string stderr):Exception(summary)
    {
        // The original stderr is held in memory only. Never serialize it into the session or logs.
        public string LocalDetail => LocalDiagnostic(stderr);
    }
    internal static string LocalDiagnostic(string stderr)
    {
        var lines=stderr.Split(['\n','\r'],StringSplitOptions.RemoveEmptyEntries)
            .Where(s=>Regex.IsMatch(s,@"(?i)^\s*(fatal|error|warning|错误|致命错误)\s*[:：]"))
            .TakeLast(4).Select(s=>{
                if(Regex.IsMatch(s,@"(?i)authorization|bearer|password|credential|cookie|token|secret|private.key|api.key|basic\s+\S+"))
                    return "已隐藏可能含凭据的错误行";
                s=Regex.Replace(s,@"(?i)\S*://\S+|\S+@\S+|\b[a-z\d_\-]{32,}\b","[已隐藏]");
                s=Regex.Replace(s,@"[\p{Cc}\p{Cf}]"," ");
                return s.Length>220?s[..220]+"…":s;
            });
        var msg=string.Join("  ",lines);
        return msg==""?"Git 未提供可显示的错误行。":msg;
    }
    public const string LocalStage="本地 Hub → 交换目录";
    public static void Export(Repo r, string share, bool localOnly=false)
    {
        if(!localOnly)Mirror(r);
        string destination = Path.GetFullPath(Path.Combine(share, r.Name + ".git"));
        string bundle=Path.Combine(destination,"transfer-"+Guid.NewGuid().ToString("N")+".bundle");
        string step="检查镜像";
        try {
            if(!Directory.Exists(r.Hub)||Run(r.Hub,"rev-parse","--is-bare-repository")!="true")
                throw new Exception("本地 Hub 不存在或不是裸仓库，请结束本轮后重新获取。");
            string Refs(string dir)=>Run(dir,"for-each-ref","--sort=refname","--format=%(objectname) %(refname)","refs/heads/server");
            string expected=Refs(r.Hub);
            if(!expected.Split('\n').Any(x=>x.EndsWith(" refs/heads/server/"+r.DefaultBranch,StringComparison.Ordinal)))
                throw new Exception("本地镜像缺少默认分支，请结束本轮后重新获取。");
            step="初始化交换仓库";
            Init(destination, true);
            step="导出镜像包";
            try {
                Run(r.Hub,"bundle","create",bundle.Replace('\\','/'),"--branches=server/*");
                step="核验镜像包";
                string relative="./"+Path.GetFileName(bundle);
                Run(destination,"bundle","verify",relative);
                step="导入交换仓库";
                Run(destination,"fetch","--atomic","--no-write-fetch-head","--no-tags","--prune","--",
                    relative,"+refs/heads/server/*:refs/heads/server/*");
                step="比对分支提交";
                if(Refs(destination)!=expected||Refs(r.Hub)!=expected)
                    throw new Exception("镜像引用不一致，未开放共享。请检查并发修改。");
            }finally{
                if(File.Exists(bundle)){
                    var last=step;
                    step="清理临时镜像包";
                    File.Delete(bundle);
                    step=last;
                }
            }
        }catch(Exception ex){throw new Exception($"{LocalStage} · {step} · {ex.Message}",ex);}
    }
    public static string Inspect(Repo r)
    {
        var w = r.LaptopWork;
        if (!Directory.Exists(Path.Combine(w, ".git")))
        {
            if (Directory.Exists(w) && Directory.EnumerateFileSystemEntries(w).Any()) throw new Exception("非空目录不是独立工作仓库");
            return "待初始化";
        }
        if (new[] { "rebase-apply", "rebase-merge", "MERGE_HEAD", "CHERRY_PICK_HEAD", "REVERT_HEAD" }.Any(f => Path.Exists(Path.Combine(w, ".git", f))))
            throw new Exception("存在未结束的 Git 操作");
        if (Run(w, "status", "--porcelain") != "") throw new Exception("工作区有修改，请先提交或暂存到 stash");
        return Exec(w, true, "symbolic-ref", "--short", "--quiet", "HEAD") ?? throw new Exception("游离 HEAD，请先切换分支");
    }
    public static Plan Fetch(Config c, Repo r, string share)
    {
        var w = r.LaptopWork;
        Inspect(r);
        bool create = !Directory.Exists(Path.Combine(w, ".git")) || Id(w, "HEAD") == "";
        if (create && !c.AutoCloneLaptopRepos) throw new Exception("配置禁止自动初始化");
        Init(w, false);
        var url = Path.Combine(share, r.Name + ".git");
        if (!Run(w, "remote").Split('\n').Contains("hub")) Run(w, "remote", "add", "hub", url);
        else if (!string.Equals(Run(w, "remote", "get-url", "hub").Replace('/', '\\'), url.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase))
            throw new Exception("已有 hub 地址与本轮共享不同，保留原配置");
        if (Exec(w, true, "config", "--get", "remote.hub.fetch") != "+refs/heads/server/*:refs/remotes/hub/*")
            Run(w, "config", "--replace-all", "remote.hub.fetch", "+refs/heads/server/*:refs/remotes/hub/*");
        Run(w, "fetch", "--no-tags", "--prune", "hub");
        if (create)
        {
            CheckBranch(r.DefaultBranch);
            Run(w, "switch", "-c", r.DefaultBranch, "--track", "hub/" + r.DefaultBranch);
            if (!string.IsNullOrWhiteSpace(r.GitUserName)) Run(w, "config", "user.name", r.GitUserName);
            if (!string.IsNullOrWhiteSpace(r.GitUserEmail)) Run(w, "config", "user.email", r.GitUserEmail);
        }
        var locals = Run(w, "for-each-ref", "--format=%(refname:strip=2)", "refs/heads").Split('\n').ToHashSet();
        foreach (string name in Run(w, "for-each-ref", "--format=%(refname:strip=3)", "refs/remotes/hub").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (name == "HEAD" || locals.Contains(name)) continue;
            CheckBranch(name);
            Run(w, "branch", "--track", name, "hub/" + name);
        }
        return Preview(c, r);
    }
    public static Plan Preview(Config c, Repo r)
    {
        var w = r.LaptopWork;
        string b = Inspect(r), t = r.Target(c, b);
        CheckBranch(b); CheckBranch(t);
        string remote = "refs/remotes/hub/", own = Id(w, remote + t);
        var protect = Protected(c, b, t);
        var basis = protect ? b : own != "" ? t : Id(w, remote + b) != "" ? b : r.DefaultBranch;
        var id = Id(w, remote + basis);
        if (id == "") throw new Exception("缺少基准分支 " + basis);
        var head = Id(w, "HEAD");
        var counts = Run(w, "rev-list", "--left-right", "--count", head + "..." + id).Split('\t');
        return new(b, t, head, basis, id, own, int.Parse(counts[0]), int.Parse(counts[1]), Run(w, "log", "-1", "--format=%h %s", head), protect);
    }
    public static string Deliver(Config c, Repo r, string share, Plan p)
    {
        if (Preview(c, r) != p) throw new Exception("计划已变化，请重新预览");
        if (p.Protected) return "保护分支，未改动";
        string w = r.LaptopWork;
        if (p.Behind > 0)
        {
            if (p.Ahead == 0) Run(w, "merge", "--ff-only", p.BaseId);
            else
            {
                if (Run(w, "rev-list", "--merges", p.BaseId + "..HEAD") != "") throw new Exception("含合并提交，请手动处理");
                Run(w, "rebase", p.BaseId);
            }
        }
        if (Inspect(r) != p.Branch) throw new Exception("当前分支改变");
        string head = Id(w, "HEAD");
        if (head == p.BaseId) return "已更新，无待交接提交";
        var file = Path.Combine(share, "inbox", r.Name + ".bundle");
        if (File.Exists(file)) throw new Exception("已有本轮交接文件，未覆盖");
        var temp = file + "." + Guid.NewGuid().ToString("N");
        try
        {
            Run(w, "bundle", "create", temp, Heads(p.Branch), "^" + p.BaseId);
            if (!Run(w, "bundle", "list-heads", temp).Equals(head + " " + Heads(p.Branch))) throw new Exception("提交发生变化");
            File.Move(temp, file);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return "已交接 " + head[..8] + "，服务器结果待确认";
    }
    public static Plan? Receive(Config c, Repo r, string share, string batch)
    {
        var file = Path.Combine(share, "inbox", r.Name + ".bundle");
        if (!File.Exists(file)) return null;
        if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) throw new Exception("拒绝链接文件");
        Run(r.Hub, "bundle", "verify", file);
        var match = Regex.Match(Run(r.Hub, "bundle", "list-heads", file), @"\A([0-9a-f]{40}|[0-9a-f]{64}) refs/heads/([^\s]+)\z");
        if (!match.Success) throw new Exception("交接文件必须仅含一个工作分支");
        string b = match.Groups[2].Value, t = r.Target(c, b), head = match.Groups[1].Value;
        CheckBranch(b); CheckBranch(t);
        if (Protected(c, b, t)) throw new Exception("拒绝上传保护分支");
        var dest = $"refs/gitbridge/{c.SyncUser}/{batch}/{b}";
        Run(r.Hub, "-c", "fetch.fsckObjects=true", "fetch", "--no-tags", file, Heads(b) + ":" + dest);
        if (Id(r.Hub, dest) != head) throw new Exception("交接校验失败");
        Mirror(r);
        var old = Id(r.Hub, Heads("server/" + t));
        if (old == "" && Id(Path.Combine(share, r.Name + ".git"), Heads("server/" + t)) != "")
            throw new Exception("服务器已删除本轮原有分支，不会自动重建");
        string basis = old != "" ? old : Id(r.Hub, Heads("server/" + r.DefaultBranch));
        var n = Run(r.Hub, "rev-list", "--left-right", "--count", head + "..." + basis).Split('\t');
        return new(b, t, head, t, basis, old, int.Parse(n[0]), int.Parse(n[1]), Run(r.Hub, "log", "-1", "--format=%h %s", head));
    }
    static string Remote(Repo r, string t) => Run(r.Hub, "ls-remote", "--refs", "--", r.ServerUrl, Heads(t)).Split('\t')[0];
    public static void Upload(Config c, Repo r, Plan p, string batch)
    {
        CheckBranch(p.Target);
        if (r.Target(c, p.Branch) != p.Target || Protected(c, p.Branch, p.Target) ||
            Id(r.Hub, $"refs/gitbridge/{c.SyncUser}/{batch}/{p.Branch}") != p.Head)
            throw new Exception("上传目标或引用变化，已停止");
        string current = Remote(r, p.Target);
        if (current == p.Head) return;
        if (current != p.RemoteId) throw new Exception("远端已变化，请重新获取计划");
        Run(r.Hub, "push", "--porcelain", "--", r.ServerUrl, p.Head + ":" + Heads(p.Target));
        if (Remote(r, p.Target) != p.Head) throw new Exception("远端未确认，重试前将重新检查");
    }
}

