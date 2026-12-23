using GitBridge;
using System.Security.Cryptography;

var root = Directory.CreateTempSubdirectory("Bridge-").FullName;
var git = new GitRunner(true);
string Dir(string name) => Directory.CreateDirectory(Path.Combine(root, name)).FullName;
Task<string> Run(string path, params string[] args) => git.Run(path, default, args);
void Check(bool ok, string step)
{
    if (!ok) throw new Exception(step);
    Console.WriteLine("PASS " + step);
}

try
{
    if (args.Contains("--p5")) { await UsabilityTests.Run(root,Check); return; }
    if (args.Contains("--replacement")) { await ReplacementTests.Run(root,Check); return; }
    if (args.Contains("--receipts")) { await ReceiptTests.Run(root,Check); return; }
    if (args.Contains("--delivery-ui")) { await DeliveryUi.Run(root,Check); return; }
    if (args.Contains("--delivery")) { await DeliveryTests.Run(root,Check); return; }
    if (args.Contains("--pages"))
    {
        var repo = Dir("pages");
        await Run(repo, "init", "-b", "main");
        var stream = new System.Text.StringBuilder();
        for (int i = 1; i <= 52; i++)
        {
            var title = $"第 {i} 次";
            stream.Append($"commit refs/heads/main\nmark :{i}\ncommitter Test <test@example.invalid> {1700000000+i} +0800\ndata {System.Text.Encoding.UTF8.GetByteCount(title)}\n{title}\n");
            if (i > 1) stream.Append($"from :{i-1}\n");
            stream.Append("\n");
        }
        await new GitRunner(true,input:stream.ToString()).Run(repo,default,"fast-import","--quiet");
        var reader = new History(repo);
        var head = await Run(repo,"rev-parse","HEAD");
        var page1 = await reader.Page(head,0,default);
        var page2 = await reader.Page(head,50,default);
        var rows = await reader.Commits(Guid.NewGuid(),page1.Take(50).ToArray());
        Check(page1.Length == 51 && page2.Length == 2 && page1[50] == page2[0] &&
            page1.Take(50).Concat(page2).Distinct().Count() == 52 && rows[0].Info.Title == "第 52 次" &&
            rows[49].Info.Title == "第 3 次" && rows.Select(r=>r.Short).Distinct().Count()==50,"50+2 paged, unique, ordered");
        return;
    }
    await UpdateTests.Run(root, Check);
    if (args.Contains("--updates")) return;
    var store = new Store(root);
    using var guard = store.Lock();
    try { using var secondLock = store.Lock(); throw new Exception("lock"); }
    catch (IOException) { Console.WriteLine("PASS lock"); }
    var state = new SyncSession(Guid.NewGuid(), Role.Server, DateTimeOffset.Now, null, Stage.Connect, []);
    Store.Save(store.SessionPath(Role.Server), state);
    Check(store.Pending(Role.Server)?.Id == state.Id && store.Pending(Role.Client) == null, "recovery isolation");
    Store.Save(store.SessionPath(Role.Server), state with { Ended = DateTimeOffset.Now });
    Check(store.Pending(Role.Server) == null && !Directory.EnumerateFiles(root, "*.tmp", SearchOption.AllDirectories).Any(), "atomic replace");
    store.Log(Role.Client, state.Id, Stage.Close, Outcome.Success);
    Check(File.ReadAllText(Path.Combine(store.Home(Role.Client), "events.log")).Split(' ').Length == 4, "diagnostic fields");
    Console.WriteLine($"Adapters (read only): {Adapter.Snapshot().Length}");
    try { Exchange.Open(store, false); throw new Exception("real sharing"); }
    catch (NotSupportedException) { Console.WriteLine("PASS real sharing disabled"); }
    var demo = new DemoExchange(store);
    var home = store.Home(Role.Server);
    string Session() => Path.Combine(home, $"demo-{demo.State!.Id:N}");
    void Reject(Action act)
    {
        try { act(); throw new Exception("unexpected success"); }
        catch (InvalidDataException) { }
        catch (InvalidOperationException) { }
        catch (IOException) { }
    }
    for (var i = 1; i <= 2; i++)
    {
        demo.Connect();
        var dir = Session();
        Reject(demo.Connect);
        var receipt = demo.Receipt();
        Check(demo.ReadCatalog() == "订单服务" && demo.ReadSnapshot().Length > 0, $"catalog + snapshot {i}");
        Reject(demo.Close);
        Reject(() => demo.Upload([0]));
        demo.Upload(receipt);
        Reject(() => demo.Upload(receipt));
        new DemoExchange(store).Close();
        Check(!Directory.Exists(dir) && demo.State == null, $"round {i} cleanup after restart");
    }
    demo.Connect();
    var interrupted = Session();
    var catalog = Path.Combine(interrupted, "catalog-v3.json");
    var snapshot = Directory.GetFiles(interrupted, "snapshot.bundle", SearchOption.AllDirectories).Single();
    var original = File.ReadAllBytes(snapshot);
    var valid = demo.Receipt();
    File.Move(catalog, catalog + ".offline");
    Reject(() => demo.ReadCatalog());
    File.Move(catalog + ".offline", catalog);
    File.WriteAllBytes(snapshot, [1]);
    Reject(() => demo.Upload(valid));
    Reject(demo.Recover);
    Check(File.Exists(catalog) && File.ReadAllBytes(snapshot).SequenceEqual(new byte[] { 1 }), "disconnect + tamper preservation");
    File.WriteAllBytes(snapshot, original);
    var extra = Path.Combine(interrupted, "unrelated");
    File.WriteAllText(extra, "keep");
    Reject(demo.Recover);
    Check(File.ReadAllText(extra) == "keep" && File.Exists(snapshot), "unexpected file retained");
    File.Delete(extra);
    new DemoExchange(store).Recover();
    demo.Recover();
    demo.Connect();
    Reject(() => demo.Upload(valid));
    demo.Recover();
    Check(!Directory.Exists(interrupted) && demo.State == null, "recovery + stale receipt rejected");
    var upstream = Dir("company.git");
    var work = Dir("同事 工作区");
    Dir("share/inbox");
    Dir("share/public");
    Dir("client/work");
    await Run(upstream, "init", "--bare", "-b", "main");
    await Run(work, "init", "-b", "main");
    await Run(work, "remote", "add", "origin", upstream);
    Task<string> G(params string[] args) => Run(work, args);
    async Task<string> Commit(string file)
    {
        File.WriteAllText(Path.Combine(work, file), file);
        await G("add", ".");
        await G("commit", "-m", file, "-m", "第二段\n第三行");
        return await G("rev-parse", "HEAD");
    }
    File.WriteAllBytes(Path.Combine(work, "data.bin"), [0, 255, 12]);
    File.WriteAllText(Path.Combine(work, ".gitignore"), "ignored/");
    var start = await Commit("初始");
    await G("switch", "-c", "dev-test");
    var dev = await Commit("功能");
    await G("switch", "main");
    var main = await Commit("独立修改");
    await G("push", "origin", "main", "dev-test");
    async Task SnapshotTest(string url, string other)
    {
        var isolated = new Store(Dir("case-" + other));
        var srv = new ServerProjects(isolated);
        Directory.CreateDirectory(isolated.Home(Role.Server));
        var candidate = await srv.Probe(url);
        var id = Guid.NewGuid();
        srv.Save(candidate, new Project(id, candidate.Source, "样例", 0, true, "main",
            [new("main", null, true), new(other, null, false)]));
        var transport = new Snapshots(isolated);
        var batch = await transport.Prepare();
        var frozen = batch.Items.Single();
        Console.WriteLine($"Bundle {other} {frozen.Bytes} bytes {frozen.Tips["main"]} {frozen.Sha256}");
        var cli = new ClientProjects(isolated);
        var dest = Dir("下载-" + other);
        cli.Save(dest, cli.Discover(), [id]);
        var path = Path.Combine(dest, "样例");
        var bundle = Path.Combine(Path.GetDirectoryName(Snapshots.Index(isolated))!, "bundles", $"{id:N}.bundle");
        var bytes = File.ReadAllBytes(bundle);
        bytes[10] ^= 1;
        File.WriteAllBytes(bundle, bytes);
        try { await transport.Import(batch.Session); throw new Exception("digest"); }
        catch (InvalidDataException) { Check(!Directory.EnumerateFileSystemEntries(dest).Any(), "digest + cleanup"); }
        bytes[10] ^= 1;
        File.WriteAllBytes(bundle, bytes);
        await transport.Import(batch.Session);
        Check(await Run(path, "rev-parse", "HEAD") == frozen.Tips["main"] &&
            await Run(path, "rev-parse", other) == frozen.Tips[other] &&
            await Run(path, "remote") == "" && await Run(path, "status", "--porcelain") == "" &&
            (await Run(path, "for-each-ref", "--format=%(refname)")).Split('\n').Length == 4, "offline checkout " + other);
        try { await transport.Import(batch.Session); throw new Exception("occupied"); }
        catch (InvalidDataException) { Check(await Run(path, "rev-parse", "HEAD") == frozen.Tips["main"], "occupied preserved"); }
    }
    await SnapshotTest(upstream, "dev-test");
    if (args.Contains("--github")) await SnapshotTest("https://github.com/ad313/git-bridge.git", "test1");
    var server = new ServerProjects(store);
    var client = new ClientProjects(store);
    var source = await server.Probe(upstream);
    Check(source.Head == "main" && source.Branches.Contains("dev-test"), "probe default branch");
    var a = new Project(Guid.NewGuid(), upstream, "项目甲", 0, true, "main",
        [new("main", null, true), new("dev-test", "dev-test", false)]);
    Reject(() => server.Save(source, a with { Branches = [new("main", "main", true)] }));
    Reject(() => server.Save(source, a with { Branches = [new("main", "absent", false)] }));
    server.Save(source, a);
    var c = a with { Id = Guid.NewGuid(), Name = "项目丙" };
    server.Save(source, c);
    await server.Prepare();
    var json = File.ReadAllText(ProjectFiles.Preview(store));
    Check(!json.Contains("company.git") && !json.Contains("Source") && !json.Contains("Protected"), "preview fields");
    var first = client.Discover();
    var code = Dir("client/work");
    Check(client.Merge(first).All(b => !b.Selected), "new projects unchecked");
    client.Save(code, first, [a.Id, c.Id]);
    server.Save(source, a with { Name = "改名", Branches = [new("main", null, true)] });
    server.Save(source, c with { Enabled = false });
    var b = a with { Id = Guid.NewGuid(), Name = "项目乙" };
    server.Save(source, b);
    Check(client.Discover().Length == 0, "invalidate preview");
    await server.Prepare();
    Reject(() => client.Save(code, first, []));
    var second = client.Discover();
    var merged = client.Merge(second);
    Check(second.Length == 2 && second.Single(p => p.Id == a.Id).Revision == 2 &&
        second.All(p => p.Id != c.Id) && merged.Single(x => x.Id == a.Id) == new Binding(a.Id, "项目甲", true)
        && merged.Single(x => x.Id == c.Id).Selected && !merged.Single(x => x.Id == b.Id).Selected, "rename + absent retained");
    File.WriteAllText(Path.Combine(Dir("client/work/项目乙"), "keep"), "original");
    Reject(() => client.Save(code, second, [b.Id]));
    Store.Save(ProjectFiles.Preview(store), new LocalPreview(4, second));
    Reject(() => client.Discover());
    Store.Save(ProjectFiles.Preview(store), new LocalPreview(3, [second[0], second[0]]));
    Reject(() => client.Discover());
    Check(File.ReadAllText(Path.Combine(code, "项目乙", "keep")) == "original", "occupied directory + incompatible catalog");
    foreach (var name in new[] { "legacy", "sibling", "concurrent" })
        await Run(root, "clone", "--no-local", upstream, name);
    await G("merge", "--no-ff", "dev-test", "-m", "合并");
    var merge = await G("rev-parse", "HEAD");
    var expected = new[] { start, dev, main, merge };
    var detailReader = new History(work);
    var mergeInfo = (await detailReader.Commits(a.Id, [merge])).Single().Info;
    Check(mergeInfo.Parents.SequenceEqual(new[] { main, dev }) && (await detailReader.Diff(mergeInfo)).Single().Path == "功能", "merge first parent");
    Check((await detailReader.Page(merge,2,default)).Length==2,"page skip");
    try { await detailReader.Page(merge,0,new CancellationToken(true)); throw new Exception("cancel"); }
    catch (OperationCanceledException) { Check(true,"page cancellation"); }
    Check(expected.ToHashSet().SetEquals((await G("rev-list", "HEAD")).Split('\n')), "merge OIDs");
    await G("switch", "dev-test");
    await G("commit", "--amend", "-m", "重写");
    var rewritten = await G("rev-parse", "HEAD");
    Check(rewritten != dev && await G("merge-base", "HEAD", dev) == start, "rewrite");
    var info = await G("show", "-s", "--format=%an %cn %aI %cI %B", start);
    Check(info.Contains("测试作者 Reviewer") && info.Contains("+08:00") && DateTimeOffset.Parse(info.Split(' ')[3]).EqualsExact(DateTimeOffset.Parse("2026-01-01T02:01:00Z"))
        && info.Contains("第二段\n第三行") && (await G("show", "--numstat", start)).Contains("-\t-\tdata.bin"), "metadata binary");
    var legacy = Dir("legacy");
    File.WriteAllText(Path.Combine(Dir("legacy/ignored"), "local"), "private");
    File.WriteAllText(Path.Combine(legacy, "draft"), "staged");
    await Run(legacy, "add", "draft");
    File.AppendAllText(Path.Combine(legacy, "draft"), "dirty");
    async Task<string> Snapshot()
    {
        var files = Directory.GetFiles(legacy, "*", SearchOption.AllDirectories)
            .Where(p => !p.StartsWith(Path.Combine(legacy, ".git") + Path.DirectorySeparatorChar))
            .Order().Select(p => p + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))));
        return string.Join("\n", files) + await Run(legacy, "show-ref") + await Run(legacy, "remote", "-v")
            + await Run(legacy, "ls-files", "-s") + await Run(legacy, "status", "--porcelain", "--ignored");
    }
    var before = await Snapshot();
    Store.Save(Path.Combine(root, "fixture.json"), new { expected, rewritten, before });
    try { await git.Run(legacy, new CancellationToken(true), "branch", "unexpected"); throw new Exception("cancel"); }
    catch (OperationCanceledException) { }
    var other = Dir("concurrent");
    await Run(other, "commit", "--allow-empty", "-m", "并发推进");
    await Run(other, "push", "origin", "main");
    Check(await Run(upstream, "rev-parse", "main") != main && await Run(Dir("sibling"), "rev-parse", "HEAD") == main
        && before.Contains("AM draft") && before.Contains("!! ignored/") && before == await Snapshot(), "concurrent upstream + legacy preservation");
}
finally
{
    foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        File.SetAttributes(path, FileAttributes.Normal);
    Directory.Delete(root, true);
    Check(!Directory.Exists(root), "cleanup");
}













