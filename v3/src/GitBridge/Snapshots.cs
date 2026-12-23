using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace GitBridge;

public record Frozen(Guid Id, int Revision, Dictionary<string,string> Tips, long Bytes, string Sha256);
public record Batch(Guid Session, Frozen[] Items);

// Private single-machine exchange. No share or upstream credentials on the client.
public partial class Snapshots(Store store)
{
    public static string Index(Store store) => Path.Combine(Path.GetDirectoryName(store.Home(Role.Client))!, "local-batch.json");
    string Bundle(Guid id) => Path.Combine(Path.GetDirectoryName(Index(store))!, "bundles", $"{id:N}.bundle");
    readonly GitRunner local = new(true);
    Task<string> Git(string dir, params string[] args) => local.Run(dir, default, args);
    static string Head(string name) => "refs/heads/" + name;

    static void Cleanup(string root)
    {
        if (!Directory.Exists(root)) return;
        ProjectFiles.Local(root);
        foreach (var path in Directory.EnumerateFileSystemEntries(root))
        {
            var attributes = File.GetAttributes(path);
            if (attributes.HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException("临时目录中出现链接，已停止清理。");
            if (attributes.HasFlag(FileAttributes.Directory)) Cleanup(path);
            else
            {
                if (attributes.HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
        }
        Directory.Delete(root);
    }

    public async Task<Batch> Prepare()
    {
        var server = new ServerProjects(store);
        await server.Prepare();
        var selected = server.All.Where(p => p.Enabled).ToArray();
        if (selected.Length == 0) throw new InvalidDataException("请先勾选仓库。");
        var items = new List<Frozen>();
        foreach (var p in selected)
        {
            var dest = Bundle(p.Id);
            var estimate=ServerProjects.IsGitHub(p.Source)?0:Storage.Size(p.Source);
            Storage.RequireSpace(Path.GetTempPath(),estimate);
            Storage.RequireSpace(dest,checked(estimate*2));
            ProjectFiles.Local(Directory.CreateDirectory(Path.GetDirectoryName(dest)!).FullName);
            var temp = Directory.CreateTempSubdirectory("BridgeSnapshot-").FullName;
            var pending = dest + "." + Guid.NewGuid().ToString("N");
            try
            {
                await Git(temp, "init", "--bare", "--template=");
                var refs = p.Branches.Select(b => Head(b.Name)).ToArray();
                await new GitRunner(true, ServerProjects.IsGitHub(p.Source)).Run(temp, default,
                    ["fetch", "--no-tags", "--no-recurse-submodules", "--", p.Source, ..refs.Select(r => $"{r}:{r}")]);
                var tips = new Dictionary<string,string>();
                foreach (var branch in p.Branches)
                {
                    var oid = await Git(temp, "rev-parse", "--verify", Head(branch.Name) + "^{commit}");
                    var tree = await Git(temp, "ls-tree", "-r", oid);
                    if (Regex.IsMatch(tree, @"(?m)^(160000|120000) ") || tree.Contains("\t.gitmodules"))
                        throw new InvalidDataException("暂不支持子模块或符号链接。");
                    var attrs = await Git(temp, "ls-tree", "-r", "--name-only", "-z", oid);
                    foreach (var file in attrs.Split('\0').Where(s => Path.GetFileName(s) == ".gitattributes"))
                        if (Regex.IsMatch(await Git(temp, "show", oid + ":" + file), @"filter\s*=\s*lfs"))
                            throw new InvalidDataException("暂不支持 Git LFS。");
                    tips.Add(branch.Name, oid);
                }
                await Git(temp, "fsck", "--full", "--no-dangling");
                await Git(temp, ["bundle", "create", pending, ..refs]);
                await Git(temp, "bundle", "verify", pending);
                using (var file = File.OpenRead(pending))
                    items.Add(new(p.Id, p.Revision, tips, file.Length, Convert.ToHexString(await SHA256.HashDataAsync(file))));
                File.Move(pending, dest, true);
            }
            finally { File.Delete(pending); Cleanup(temp); }
        }
        var batch = new Batch(Guid.NewGuid(), items.ToArray());
        await PrepareHistory(batch, selected);
        return batch;
    }

    public async Task<string[]> Import(Guid session, Action<string>? progress = null, Guid? only = null)
    {
        var client = new ClientProjects(store);
        var settings = client.Settings;
        var root = ProjectFiles.Local(settings.Root);
        var batch = ProjectFiles.Read(Index(store), new Batch(Guid.Empty, []));
        if (session == Guid.Empty || batch.Session != session) throw new InvalidDataException("请重新准备快照并刷新清单。");
        var results = new List<string>();
        foreach (var project in client.Discover())
        {
            var binding = client.Merge([project]).Single(b => b.Id == project.Id);
            if (!binding.Selected || only != null && project.Id != only) continue;
            var item = batch.Items.Single(b => b.Id == project.Id && b.Revision == project.Revision);
            var target = Path.Combine(root, binding.Folder);
            if (Path.Exists(target)) throw new InvalidDataException($"请使用尚不存在的目录：{binding.Folder}");
            var source = Bundle(item.Id);
            ProjectFiles.Local(Path.GetDirectoryName(source)!);
            if (File.GetAttributes(source).HasFlag(FileAttributes.ReparsePoint) ||
                new FileInfo(source).Length != item.Bytes || !item.Tips.Keys.ToHashSet().SetEquals(project.Branches.Select(b => b.Name)))
                throw new InvalidDataException("快照范围或大小已变化。");
            Storage.RequireSpace(root,checked(item.Bytes*3));
            var temp = Path.Combine(root, ".bridge-" + Guid.NewGuid().ToString("N"));
            var repo = Path.Combine(temp, "work");
            var copy = Path.Combine(temp, "snapshot.bundle");
            Directory.CreateDirectory(temp);
            try
            {
                using (var input = File.OpenRead(source))
                using (var output = new FileStream(copy, FileMode.CreateNew, FileAccess.Write))
                using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                {
                    var buffer = new byte[1024 * 1024];
                    int count;
                    while ((count = await input.ReadAsync(buffer)) != 0)
                    {
                        await output.WriteAsync(buffer.AsMemory(0, count));
                        hash.AppendData(buffer, 0, count);
                        progress?.Invoke($"{project.Name}    {input.Position:N0} / {item.Bytes:N0} 字节");
                    }
                    if (Convert.ToHexString(hash.GetHashAndReset()) != item.Sha256)
                        throw new InvalidDataException("快照摘要不一致，已停止导入。");
                }
                Directory.CreateDirectory(repo);
                await Git(repo, "init", "--template=", "-b", project.DefaultBranch);
                await Git(repo, "bundle", "verify", copy);
                var heads = (await Git(repo, "bundle", "list-heads", copy)).Split('\n').Select(l => l.TrimEnd());
                if (!heads.ToHashSet().SetEquals(item.Tips.Select(t => $"{t.Value} {Head(t.Key)}")))
                    throw new InvalidDataException("快照分支与清单不一致。");
                string Tracking(string branch) => $"refs/bridge/{project.Id:N}/{branch}";
                await Git(repo, ["fetch", "--no-tags", "--no-recurse-submodules", copy,
                    ..item.Tips.Keys.Select(b => $"{Head(b)}:{Tracking(b)}")]);
                foreach (var (branch, oid) in item.Tips)
                {
                    if (await Git(repo, "rev-parse", Tracking(branch)) != oid) throw new InvalidDataException("提交校验失败。");
                    await Git(repo, "update-ref", Head(branch), oid);
                }
                await Git(repo, "checkout", project.DefaultBranch);
                await Git(repo, "fsck", "--full", "--no-dangling");
                if (await Git(repo, "status", "--porcelain") != "" || await Git(repo, "remote") != "")
                    throw new InvalidDataException("检出状态异常。");
                var history=await CacheBundle(Role.Client, item);
                Directory.Move(repo, target);
                Record(new(item.Id, target, Workspace.Identity(target), item.Tips, "首次获取"));
                await new Journal(store,Role.Client).Record(session,await history.CompareAll(project.Name,item,null),"本地已更新");
                results.Add(project.Name);
            }
            finally { Cleanup(temp); }
        }
        if (results.Count == 0) throw new InvalidDataException("请先选择项目。");
        return results.ToArray();
    }
}

