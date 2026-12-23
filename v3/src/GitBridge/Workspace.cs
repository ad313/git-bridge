using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace GitBridge;

public record WorkingState(string Identity, string Branch, string Head, string Index, string Block, string Remotes);
public record LinkState(Guid Id, string Path, string Identity, Dictionary<string,string> Imported, string Result, Guid? Namespace = null);
public record Plan(Guid Session, Frozen Item, string Target, Changes Changes, WorkingState? State,
    Delta? Local, string Message, bool Bind, bool Advance, string? Common = null)
{
    public bool CanImport => Changes.Branches.Length > 0 && (State == null ||
        !Bind && Local != null && Common == null && State.Block == "" && !Changes.Branches.Any(b => b.Removed.Length > 0) &&
        (Advance || Local.Added.Length == 0 || Local.Removed.Length > 0));
}

public static class Workspace
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll")]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle, [Out] byte[] info);

    public static string Identity(string path)
    {
        return DirectoryIdentity(Path.Combine(path, ".git"));
    }

    public static string DirectoryIdentity(string path)
    {
        var dir = ProjectFiles.Local(path);
        using var handle = CreateFileW(dir, 0, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
        byte[] data = new byte[52];
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, data)) throw new InvalidDataException("无法确认仓库身份。");
        return Convert.ToHexString(data[28..32]) + Convert.ToHexString(data[44..]) + Convert.ToHexString(data[4..12]);
    }

    public static Task<string> Git(string path, params string[] args) =>
        new GitRunner(true).Run(path, default, ["-c", "core.hooksPath=NUL", "-c", "core.fsmonitor=false",
            "-c", "core.untrackedCache=false", "-c", "submodule.recurse=false", ..args]);

    public static async Task<WorkingState> Inspect(string path)
    {
        var identity = Identity(path);
        var dir = Path.Combine(path, ".git");
        ProjectFiles.Local(Path.Combine(dir, "objects"));
        string[] forbidden = ["commondir","shallow","objects/info/alternates","info/grafts","info/sparse-checkout","config.worktree"];
        if (forbidden.Any(f => Path.Exists(Path.Combine(dir, f))) || path.Contains(';'))
            throw new InvalidDataException("暂不支持浅仓库、稀疏或共享对象工作区。");
        var config = await Git(path, "config", "--local", "--no-includes", "--name-only", "--list");
        if (Regex.IsMatch(config, @"(?im)^(include(if)?\.|filter\.|extensions\.|core\.(worktree|sparsecheckout)|remote\..*\.promisor|branch\..*\.mergeoptions|merge\..*\.driver|url\.)"))
            throw new InvalidDataException("仓库含特殊配置，无法安全自动更新。");
        var top = await Git(path, "rev-parse", "--show-toplevel");
        if (!Path.GetFullPath(top).Equals(Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择仓库根目录。");
        var branch = await Git(path, "branch", "--show-current");
        var head = await Git(path, "rev-parse", "--verify", "HEAD");
        var block = "";
        string[] busy = ["MERGE_HEAD","CHERRY_PICK_HEAD","REVERT_HEAD","REBASE_HEAD","rebase-merge","rebase-apply",
            "sequencer","BISECT_LOG","index.lock","AUTO_MERGE"];
        if (branch.Length == 0) block = "HEAD 已分离，请先切回分支";
        else if (busy.Any(f => Path.Exists(Path.Combine(dir, f)))) block = "存在进行中的 Git 操作或索引锁";
        else if ((await Git(path, "status", "--porcelain=v1", "-z", "--untracked-files=all", "--ignore-submodules=none")).Length != 0)
            block = "有未提交、暂存或未跟踪文件";
        else if ((await Git(path, "ls-files", "-v", "-z")).Split('\0').Any(s => s.Length > 0 && s[0] != 'H'))
            block = "索引包含跳过检查的文件";
        var index = Path.Combine(dir, "index");
        return new(identity, branch, head, File.Exists(index) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(index))) : "",
            block, (await Git(path, "remote")).Replace('\n',' '));
    }

    public static async Task<string> CheckPaths(string path, History history, Delta delta)
    {
        var before = (await history.Read("ls-tree", "-rz", "--name-only", delta.From!)).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var after = (await history.Read("ls-tree", "-rz", "--name-only", delta.To)).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var spellings = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var tracked = before.ToHashSet();
        var files = before.Concat(after).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var file in before.Concat(after))
        {
            var current = path;
            foreach (var segment in file.Split('/'))
            {
                if (segment is "." or ".." || segment.EndsWith('.') || segment.EndsWith(' ') ||
                    segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || segment.Contains('\uFFFD'))
                    return "无法安全识别路径：" + file;
                current = Path.Combine(current, segment);
                if (spellings.TryGetValue(current, out var existing) && existing != current) return "大小写冲突：" + file;
                spellings[current] = current;
                if (files.Contains(Path.GetRelativePath(path, current).Replace('\\','/')) && current != Path.Combine(path, file.Replace('/','\\')))
                    return "目录和文件类型变化：" + file;
            }
        }
        var changed = (await history.Read("diff", "--no-renames", "--name-only", "-z", delta.From!, delta.To)).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        foreach (var file in changed)
        {
            var current = path;
            var parts = file.Split('/');
            for (int i = 0; i < parts.Length; i++)
            {
                var entry = new DirectoryInfo(current).EnumerateFileSystemInfos(parts[i]).SingleOrDefault();
                if (entry == null)
                {
                    if (tracked.Contains(file)) return "原文件缺失：" + file;
                    break;
                }
                if (entry.Name != parts[i] || entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    return "大小写或链接冲突：" + file;
                if (i < parts.Length - 1 && entry is not DirectoryInfo) return "路径被占用：" + file;
                if (i == parts.Length - 1 && (!tracked.Contains(file) || entry is DirectoryInfo || entry.Attributes.HasFlag(FileAttributes.ReadOnly)))
                    return "忽略文件、只读文件或目录冲突：" + file;
                current = entry.FullName;
            }
        }
        return "";
    }
}



