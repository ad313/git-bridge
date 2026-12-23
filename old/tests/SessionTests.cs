using System.Text;

static class SessionTests
{
    public static void Run(string root, Repo repo, Action<bool, string> check)
    {
        string prior = Environment.CurrentDirectory;
        string exchange = Path.Combine(root, "test-exchange");
        var scripts = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../scripts"));
        var backup = Path.Combine(root, "state", "adapter.json");
        bool denyRestore = true;
        var calls = new List<string>();
        void Mock(string step)
        {
            calls.Add(step);
            if (step == "Backup") File.WriteAllText(backup, "{}");
            if (step == "Restore")
            {
                if (denyRestore) throw new IOException("simulated");
                File.Delete(backup);
            }
        }
        Flow Open()
        {
            var f = new Flow { Simulate = Mock, TestExchange = exchange };
            f.Initialize(); return f;
        }
        try
        {
            Environment.CurrentDirectory = root;
            Directory.CreateDirectory("scripts");
            foreach (var s in Directory.GetFiles(scripts, "*.ps1")) File.Copy(s, Path.Combine("scripts", Path.GetFileName(s)));
            File.WriteAllText("config.psd1", $$"""
            @{
              SyncUser='tester';Adapter=@{Desktop='fake';Laptop='fake2'}
              DirectIP=@{Desktop='10.0.0.1';Laptop='10.0.0.2'}
              HubRoot='{{root}}'
              Repos=@(@{Name='demo';ServerUrl='{{repo.ServerUrl}}';DefaultBranch='main';Hub='{{repo.Hub}}';LaptopWork='{{repo.LaptopWork}}';ServerPrefix='feature';ServerIncludeUser=$true})
            }
            """, Encoding.UTF8);
            var f = Open(); f.Role(true);
            void Step(string expected) { f.Next(default); check(f.Phase == expected, "会话 " + expected); }
            Step("Export"); Step("Backup"); Step("Direct");
            f = Open();
            check(f.Phase == "Recovery", "换线时退出后恢复优先");
            f.Abort();
            try { f.Next(default); } catch (IOException) { }
            check(f.Saved, "恢复失败保留备份");
            denyRestore = false; Step("End"); Step("Ready");
            Step("Export"); Step("Backup"); Step("Direct"); Step("Waiting");
            f = Open();
            check(f.Phase == "Waiting", "重启保留共享阶段");
            Step("Restore"); Step("Review"); Step("End"); Step("Ready");
            f.Role(false); f = Open();
            check(!f.Desktop, "记住角色");
            Step("Backup"); Step("Direct"); Step("Fetch");
            f.Next(default);
            check(f.Phase == "Fetch" && f.S.Jobs.Single().Status.Contains("hub 地址"), "保留不匹配的旧远端");
            Git.Run(repo.LaptopWork, "remote", "set-url", "hub", Path.Combine(exchange, "demo.git"));
            Step("Deliver");
            check(f.S.Jobs.Single().Plan?.Target == "feature/tester/login", "实际 PSD1 映射");
            Step("Restore"); Step("End");
            check(calls.Count(x => x == "Restore") == 4 && !f.Saved, "模拟恢复次数与清理");
        }
        finally { Environment.CurrentDirectory = prior; }
    }
}

