using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GitBridge;

public interface IExchange
{
    void Connect();
    string ReadCatalog();
    byte[] ReadSnapshot();
    void Upload(byte[] payload);
    void Close();
    void Recover();
}

public static class Exchange
{
    public static IExchange Open(Store store, bool simulate) => simulate
        ? new DemoExchange(store)
        : throw new NotSupportedException("真实共享未开放。请使用本地演示。");
}

public enum DemoStep { Preparing, Published, Delivered, Closing }
public record DemoState(Guid Id, DemoStep Step);

/// <summary>Single-machine rehearsal. Only synthetic, byte-for-byte known files are accepted.</summary>
public sealed class DemoExchange(Store store) : IExchange
{
    const string Repo = "11111111111111111111111111111111";
    const string Name = "订单服务";
    static readonly byte[] Sample = Encoding.UTF8.GetBytes("Git Bridge V3 · 合成快照\n");
    string Journal => Path.Combine(store.Home(Role.Server), "demo.json");
    public DemoState? State
    {
        get
        {
            RejectLink(store.Home(Role.Server));
            RejectLink(Journal);
            if (!File.Exists(Journal)) return null;
            var state = JsonSerializer.Deserialize<DemoState>(File.ReadAllBytes(Journal));
            return state is { Id: var id } && id != Guid.Empty && Enum.IsDefined(state.Step)
                ? state : throw new InvalidDataException();
        }
    }

    static void RejectLink(string path)
    {
        try
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("模拟目录含链接。");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }

    sealed class Layout
    {
        public readonly string[] Dirs;
        public readonly string Catalog, Snapshot, Reply;
        public readonly byte[] CatalogBytes, ReplyBytes;
        public Layout(string home, Guid id)
        {
            var sessionId = id.ToString("N");
            var root = Path.Combine(home, "demo-" + sessionId);
            var projects = Path.Combine(root, "projects");
            var project = Path.Combine(projects, Repo);
            var inbox = Path.Combine(project, "inbox");
            var transfer = Path.Combine(inbox, sessionId);
            Dirs = [root, projects, project, inbox, transfer];
            Catalog = Path.Combine(root, "catalog-v3.json");
            Snapshot = Path.Combine(project, "snapshot.bundle");
            Reply = Path.Combine(transfer, "sample.txt");
            foreach (var path in Dirs.Concat([Catalog, Snapshot, Reply])) RejectLink(path);
            var sha256 = Convert.ToHexString(SHA256.HashData(Sample));
            CatalogBytes = JsonSerializer.SerializeToUtf8Bytes(new
            {
                version = 3, sessionId,
                projects = new[] { new { repoId = Repo, name = Name, revision = 1,
                    defaultBranch = "main",
                    branches = new[] { new { name = "main", oid = new string('1', 40), target = (string?)null } },
                    snapshot = new { bytes = Sample.Length, sha256 } } }
            });
            ReplyBytes = Encoding.UTF8.GetBytes($"received {sessionId} {sha256}\n");
        }
    }

    Layout Paths(DemoState state) => new(store.Home(Role.Server), state.Id);
    DemoState Current => State ?? throw new InvalidOperationException();
    static void Create(string path, byte[] data)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(data);
        file.Flush(true);
    }

    static byte[] Verify(string path, byte[] expected)
    {
        using var file = File.OpenRead(path);
        if (file.Length != expected.Length) throw new InvalidDataException();
        var data = new byte[expected.Length];
        file.ReadExactly(data);
        if (!data.AsSpan().SequenceEqual(expected)) throw new InvalidDataException();
        return data;
    }

    public void Connect()
    {
        if (State != null) throw new InvalidOperationException();
        var state = new DemoState(Guid.NewGuid(), DemoStep.Preparing);
        var paths = Paths(state);
        if (Path.Exists(paths.Dirs[0])) throw new IOException();
        Store.Save(Journal, state);
        Directory.CreateDirectory(paths.Dirs[3]);
        Create(paths.Snapshot, Sample);
        Create(paths.Catalog, paths.CatalogBytes);
        Store.Save(Journal, state with { Step = DemoStep.Published });
    }

    public string ReadCatalog()
    {
        var state = Current;
        if (state.Step is not (DemoStep.Published or DemoStep.Delivered)) throw new InvalidOperationException();
        var paths = Paths(state);
        using var json = JsonDocument.Parse(Verify(paths.Catalog, paths.CatalogBytes));
        return json.RootElement.GetProperty("projects")[0].GetProperty("name").GetString()!;
    }

    public byte[] ReadSnapshot()
    {
        ReadCatalog();
        return Verify(Paths(Current).Snapshot, Sample);
    }

    public byte[] Receipt()
    {
        var snapshot = ReadSnapshot();
        return Encoding.UTF8.GetBytes($"received {Current.Id:N} {Convert.ToHexString(SHA256.HashData(snapshot))}\n");
    }

    public void Upload(byte[] payload)
    {
        var state = Current;
        var paths = Paths(state);
        if (state.Step != DemoStep.Published || !Receipt().SequenceEqual(payload))
            throw new InvalidDataException();
        Directory.CreateDirectory(paths.Dirs[4]);
        if (!File.Exists(paths.Reply)) Create(paths.Reply, payload);
        Verify(paths.Reply, paths.ReplyBytes);
        Store.Save(Journal, state with { Step = DemoStep.Delivered });
    }

    public void Close()
    {
        var state = Current;
        if (state.Step != DemoStep.Delivered) throw new InvalidOperationException();
        ReadSnapshot();
        var paths = Paths(state);
        Verify(paths.Reply, paths.ReplyBytes);
        Recover();
    }

    public void Recover()
    {
        if (State is not { } state) return;
        var paths = Paths(state);
        var files = new Dictionary<string, byte[]>
        {
            [paths.Reply] = paths.ReplyBytes, [paths.Catalog] = paths.CatalogBytes, [paths.Snapshot] = Sample
        };
        var allowed = paths.Dirs.Concat(files.Keys).ToHashSet(StringComparer.Ordinal);
        foreach (var dir in paths.Dirs.Where(Directory.Exists))
            if (Directory.EnumerateFileSystemEntries(dir).Any(p => !allowed.Contains(p)))
                throw new InvalidDataException();
        foreach (var (path, expected) in files)
            if (File.Exists(path)) Verify(path, expected);
        Store.Save(Journal, state with { Step = DemoStep.Closing });
        foreach (var file in files.Keys.Where(File.Exists)) File.Delete(file);
        foreach (var dir in paths.Dirs.Reverse().Where(Directory.Exists)) Directory.Delete(dir);
        File.Delete(Journal);
    }
}

