using System.Text.RegularExpressions;

namespace GitBridge;

public record Delta(string Branch, string? From, string To, string[] Added, string[] Removed)
{
    public string Summary => From == null ? "首次获取" : Removed.Length > 0 ?
        $"历史重写 · 新增 {Added.Length} · 原分支不再包含 {Removed.Length}" : $"新增 {Added.Length}";
}

public record Changes(Guid Id, string Name, string Repo, Delta[] Branches, string? Alternate = null)
{
    public string[] Unique => Branches.SelectMany(b => b.Added).Distinct().ToArray();
    public string Summary => Branches.All(b => b.From == null) ? "首次获取" :
        Branches.Any(b => b.Removed.Length > 0) ? $"历史重写 · 查看 {Unique.Length} 条新增" :
        $"新增 {Unique.Length}" + (Branches.Any(b => b.From == null) ? " · 含首次分支" : "");
}

public record FileChange(string Status, string Path, string? OldPath, int? Added, int? Deleted);
public record CommitRow(CommitInfo Info, string Short);

public class History(string repo, string? alternate = null)
{
    readonly GitRunner git = new(true, alternate: alternate);
    public Task<string> Read(params string[] args) => git.Run(repo, default, args);
    static string[] Lines(string data) => data.Split(['\r','\n'], StringSplitOptions.RemoveEmptyEntries);
    static void Validate(string oid)
    {
        if (!Regex.IsMatch(oid, @"\A(?:[a-f0-9]{40}|[a-f0-9]{64})\z")) throw new InvalidDataException("无效提交 ID。");
    }
    public async Task<Delta> Compare(string branch, string? from, string to)
    {
        Validate(to);
        if (from == null || from == to) return new(branch, from, to, [], []);
        Validate(from);
        var lines = Lines(await Read("rev-list", "--topo-order", "--left-right", from + "..." + to));
        return new(branch, from, to, lines.Where(s => s[0] == '>').Select(s => s[1..]).ToArray(),
            lines.Where(s => s[0] == '<').Select(s => s[1..]).ToArray());
    }

    public async Task<Changes> CompareAll(string name, Frozen item, Dictionary<string,string>? prior)
    {
        var ranges = new List<Delta>();
        foreach (var (branch, tip) in item.Tips)
            ranges.Add(await Compare(branch, prior?.GetValueOrDefault(branch), tip));
        return new(item.Id, name, repo, ranges.ToArray(), alternate);
    }

    public async Task<string[]> Page(string head, int offset, CancellationToken token)
    {
        Validate(head);
        return Lines(await git.Run(repo, token, "rev-list", "--topo-order", "--skip=" + offset, "-n", "51", head));
    }

    public async Task<CommitRow[]> Commits(Guid id, string[] oids, CancellationToken token = default)
    {
        if (oids.Length == 0) return [];
        foreach (var oid in oids) Validate(oid);
        var fields = (await git.Run(repo, token, ["log", "--no-walk=unsorted", "--no-show-signature",
            "--format=%H%x00%h%x00%P%x00%an%x00%ae%x00%aI%x00%cn%x00%ce%x00%cI%x00%B%x00", ..oids, "--"])).Split('\0');
        var rows = new Dictionary<string,CommitRow>();
        for (int i = 0; i + 10 < fields.Length; i += 10)
        {
            var oid = fields[i].TrimStart('\r','\n');
            var message = fields[i+9];
            Signature Person(int n) => new(fields[i+n], fields[i+n+1], DateTimeOffset.Parse(fields[i+n+2]));
            rows.Add(oid, new(new(id, oid, [..fields[i+2].Split(' ', StringSplitOptions.RemoveEmptyEntries)],
                message.Split('\n')[0].TrimEnd('\r'), message, Person(3), Person(6)), fields[i+1]));
        }
        return oids.Select(oid => rows[oid]).ToArray();
    }

    public async Task<FileChange[]> Diff(CommitInfo c, CancellationToken token = default)
    {
        Validate(c.Oid);
        string[] range = c.Parents.Length == 0 ? ["--root", c.Oid] : [c.Parents[0], c.Oid];
        async Task<string[]> Fields(string mode) => (await git.Run(repo, token,
            ["diff-tree", "--no-commit-id", "--no-ext-diff", "--no-textconv", "-r", "-M", "-z", mode, ..range, "--"])).Split('\0');
        var names = await Fields("--name-status");
        var counts = await Fields("--numstat");
        var list = new List<FileChange>();
        int j = 0;
        for (int i = 0; i < names.Length - 1;)
        {
            var code = names[i++];
            var old = code[0] is 'R' or 'C' ? names[i++] : null;
            var path = names[i++];
            var stats = counts[j++].Split('\t', 3);
            if (old != null ? stats[2] != "" || counts[j++] != old || counts[j++] != path : stats[2] != path)
                throw new InvalidDataException("文件统计与路径不匹配。");
            int? Number(string s) => s == "-" ? null : int.Parse(s);
            list.Add(new(code, path, old, Number(stats[0]), Number(stats[1])));
        }
        if (j != counts.Length - 1) throw new InvalidDataException("文件统计不完整。");
        return list.ToArray();
    }
}
