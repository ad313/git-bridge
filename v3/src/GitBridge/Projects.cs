using System.Text.Json;
using System.Text.RegularExpressions;

namespace GitBridge;

public record BranchRule(string Name, string? Target, bool Protected);
public record Project(Guid Id, string Source, string Name, int Revision, bool Enabled,
    string DefaultBranch, BranchRule[] Branches);
public record Candidate(string Source, string Name, string Head, string[] Branches);
public record PreviewBranch(string Name, string? Target);
public record PreviewProject(Guid Id, string Name, int Revision, string DefaultBranch, PreviewBranch[] Branches);
public record LocalPreview(int Version, PreviewProject[] Projects);
public record Binding(Guid Id, string Folder, bool Selected);
public record ClientSettings(string Root, Binding[] Bindings);

public static class ProjectFiles
{
    public static string Preview(Store store) => Path.Combine(Path.GetDirectoryName(store.Home(Role.Client))!, "local-preview.json");
    public static T Read<T>(string path, T empty) where T : class =>
        !File.Exists(path) ? empty : JsonSerializer.Deserialize<T>(File.ReadAllBytes(path)) ?? throw new InvalidDataException();

    public static string Local(string path)
    {
        if (!Regex.IsMatch(path, @"^[A-Za-z]:[\\/]") || path[2..].Contains(':'))
            throw new InvalidDataException("请选择本机磁盘上的目录。");
        var dir = new DirectoryInfo(path);
        if (new DriveInfo(dir.Root.FullName).DriveType != DriveType.Fixed)
            throw new InvalidDataException("请使用本机固定磁盘。");
        for (var item = dir; item != null; item = item.Parent)
            if (!item.Exists || item.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("目录不存在或包含链接。");
        return dir.FullName;
    }

    public static void Check(string name, string head, PreviewBranch[] branches)
    {
        if (!Regex.IsMatch(name, @"\A[\p{L}\p{N}_-][\p{L}\p{N}_ .-]{0,63}\z") ||
            name != name.TrimEnd(' ', '.') || Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])(\.|$)", RegexOptions.IgnoreCase))
            throw new InvalidDataException("请使用有效的项目目录名。");
        var names = branches.Select(b => b.Name).ToArray();
        if (!names.Contains(head) || names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Length ||
            branches.Any(b => !Regex.IsMatch(b.Name, @"\A[\p{L}\p{N}_][\p{L}\p{N}_./-]*\z") ||
                b.Name.Split('/').Any(p => p.Length == 0 || p.StartsWith('.') || p.EndsWith('.') || p.EndsWith(".lock") || p.Contains("..")) ||
                b.Target != null && !names.Contains(b.Target)))
            throw new InvalidDataException("请检查分支名，并勾选默认分支和所有目标分支。");
    }
}

public class ServerProjects(Store store)
{
    string FileName => Path.Combine(store.Home(Role.Server), "projects.json");
    public Project[] All => ProjectFiles.Read<Project[]>(FileName, []);
    public static bool IsGitHub(string value) => Regex.IsMatch(value, @"\Ahttps://github\.com/[A-Za-z0-9_-]+/[A-Za-z0-9_-][A-Za-z0-9_.-]*\z");
    public async Task<Candidate> Probe(string input)
    {
        var path = IsGitHub(input) ? input : ProjectFiles.Local(input);
        var lines = (await new GitRunner(true, IsGitHub(path)).Run(store.Home(Role.Server), default,
            "ls-remote", "--symref", "--", path, "HEAD", "refs/heads/*")).Split('\n');
        var names = lines.Select(l => l.TrimEnd().Split('\t')).Where(p => p.Length == 2 && p[1].StartsWith("refs/heads/"))
            .Select(p => p[1][11..]).Order().ToArray();
        if (names.Length == 0) throw new InvalidDataException("仓库没有可读取的分支。");
        var head = lines.FirstOrDefault(l => l.StartsWith("ref: refs/heads/"))?.Split('\t')[0][16..];
        return new(path, Regex.Replace(Path.GetFileName(Path.TrimEndingDirectorySeparator(path)), @"\.git$", ""), names.Contains(head) ? head! : names[0], names);
    }

    public void Save(Candidate remote, Project draft)
    {
        var all = All;
        var previous = all.SingleOrDefault(p => p.Id == draft.Id);
        if (draft.Source != remote.Source || previous != null && previous.Source != draft.Source)
            throw new InvalidDataException("更换上游请添加新项目。");
        if (draft.Branches.Any(b => !remote.Branches.Contains(b.Name) ||
            b.Target != null && draft.Branches.Any(t => t.Name == b.Target && t.Protected)))
            throw new InvalidDataException("目标已受保护或分支不可见，请检查设置。");
        ProjectFiles.Check(draft.Name, draft.DefaultBranch, Public(draft).Branches);
        var updated = draft with { Revision = (previous?.Revision ?? 0) + 1 };
        Write(all.Where(p => p.Id != draft.Id).Append(updated).ToArray());
    }

    public void Write(Project[] projects)
    {
        if (projects.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != projects.Length)
            throw new InvalidDataException("已有同名项目，请换一个名称。");
        File.Delete(Snapshots.Index(store));
        File.Delete(ProjectFiles.Preview(store));
        Store.Save(FileName, projects);
    }
    static PreviewProject Public(Project p) => new(p.Id, p.Name, p.Revision, p.DefaultBranch,
        p.Branches.Select(b => new PreviewBranch(b.Name, b.Target)).ToArray());

    public async Task Prepare()
    {
        File.Delete(Snapshots.Index(store));
        File.Delete(ProjectFiles.Preview(store));
        var active = All.Where(p => p.Enabled).ToArray();
        foreach (var project in active)
        {
            var current = await Probe(project.Source);
            if (project.Branches.Any(b => !current.Branches.Contains(b.Name) ||
                b.Target != null && project.Branches.Any(t => t.Name == b.Target && t.Protected)))
                throw new InvalidDataException("分支已变化或目标受保护，请重新编辑项目。");
            ProjectFiles.Check(project.Name, project.DefaultBranch, Public(project).Branches);
        }
        Store.Save(ProjectFiles.Preview(store), new LocalPreview(3, active.Select(Public).ToArray()));
    }
}

public class ClientProjects(Store store)
{
    string FileName => Path.Combine(store.Home(Role.Client), "selection.json");
    public ClientSettings Settings => ProjectFiles.Read(FileName, new ClientSettings("", []));
    public PreviewProject[] Discover()
    {
        var list = ProjectFiles.Read(ProjectFiles.Preview(store), new LocalPreview(3, []));
        if (list.Version != 3 || list.Projects.Any(p => p.Id == Guid.Empty || p.Revision < 1) ||
            list.Projects.Select(p => p.Id).Distinct().Count() != list.Projects.Length)
            throw new InvalidDataException("请在台式机重新生成预览。");
        foreach (var p in list.Projects) ProjectFiles.Check(p.Name, p.DefaultBranch, p.Branches);
        return list.Projects;
    }

    public Binding[] Merge(PreviewProject[] projects)
    {
        var saved = Settings.Bindings.ToList();
        if (saved.Select(b => b.Folder).Distinct(StringComparer.OrdinalIgnoreCase).Count() != saved.Count ||
            saved.Any(b => string.IsNullOrWhiteSpace(b.Folder) || b.Folder != Path.GetFileName(b.Folder) ||
                b.Folder.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || b.Folder != b.Folder.TrimEnd(' ', '.')))
            throw new InvalidDataException("本机目录映射异常，请核对记录。");
        foreach (var p in projects.Where(p => saved.All(b => b.Id != p.Id)))
        {
            var folder = p.Name;
            for (int i = 2; saved.Any(b => b.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase)); i++)
                folder = $"{p.Name}-{i}";
            saved.Add(new(p.Id, folder, false));
        }
        return saved.ToArray();
    }

    public void Save(string root, PreviewProject[] shown, Guid[] selected, IReadOnlyDictionary<Guid,string>? folders = null)
        => Store.Save(FileName,Selection(root,shown,selected,folders));

    internal ClientSettings Selection(string root, PreviewProject[] shown, Guid[] selected, IReadOnlyDictionary<Guid,string>? folders)
    {
        root = ProjectFiles.Local(root);
        if (!Discover().Select(p => (p.Id, p.Revision)).SequenceEqual(shown.Select(p => (p.Id, p.Revision))))
            throw new InvalidDataException("项目已更新，请重新进入项目列表。");
        var items = Merge(shown).Select(b => shown.Any(p => p.Id == b.Id)
            ? b with { Selected = selected.Contains(b.Id) } : b).ToArray();
        if (folders != null)
        {
            for (int i = 0; i < items.Length; i++)
            {
                var binding = items[i];
                if (!folders.TryGetValue(binding.Id, out var folder) || folder == binding.Folder) continue;
                if (new Snapshots(store).Link(binding.Id) != null)
                    throw new InvalidDataException("已绑定的项目不能更改目录。");
                if (string.IsNullOrWhiteSpace(folder) || folder != Path.GetFileName(folder) ||
                    folder.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || folder != folder.TrimEnd(' ', '.') ||
                    folder.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
                    Regex.IsMatch(folder, @"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])(\.|$)", RegexOptions.IgnoreCase))
                    throw new InvalidDataException("请填写工作根下的单级目录名。");
                items[i] = binding with { Folder = folder };
            }
            if (items.Select(i => i.Folder).Distinct(StringComparer.OrdinalIgnoreCase).Count() != items.Length)
                throw new InvalidDataException("目录已分配给其他项目。");
        }
        foreach (var item in items.Where(b => selected.Contains(b.Id)))
        {
            var path = Path.Combine(root, item.Folder);
            if (File.Exists(path) || Directory.Exists(path) &&
                (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) || Directory.EnumerateFileSystemEntries(path).Any() && !Directory.Exists(Path.Combine(path, ".git"))))
                throw new InvalidDataException($"目录 {item.Folder} 已占用，请选择其他工作根。");
        }
        return new(root,items);
    }
}




