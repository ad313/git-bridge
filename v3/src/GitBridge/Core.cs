using System.Collections.Immutable;
using System.Text.Json;
using System.Diagnostics;
using System.Net.NetworkInformation;

namespace GitBridge;

public enum Role { Server, Client }
public enum Stage { Prepare, Connect, Transfer, Close, Review, Push, Verify }
public enum Outcome { Success, Skipped, Failed, Unknown, Cancelled }
public record ProjectResult(Guid RepoId, Stage Stage, Outcome Result);
public record SyncSession(Guid Id, Role Role, DateTimeOffset Started, DateTimeOffset? Ended,
    Stage Stage, ImmutableArray<ProjectResult> Results)
{
    public bool Partial => Results.Any(r => r.Result == Outcome.Success)
        && Results.Any(r => r.Result is Outcome.Failed or Outcome.Unknown or Outcome.Cancelled);
}
public record CommitRange(Guid Id, Guid RepoId, string Name, string Source, string Target,
    string Direction, string? From, string To, ImmutableArray<string> Oids, string? Error, Guid Batch);
public record Signature(string Name, string Email, DateTimeOffset Time);
public record CommitInfo(Guid RepoId, string Oid, ImmutableArray<string> Parents,
    string Title, string Message, Signature Author, Signature Committer);
public record SyncEvent(Guid Id, Guid Session, Guid RepoId, Guid Range, Guid Operation,
    Outcome Result, DateTimeOffset Time, string ReasonCode, string? VerifiedOid);
public record ReviewGroup(Guid Operation, Guid RepoId, string UpstreamId, string Source,
    string Target, long RuleVersion, string Baseline, string UpstreamHead, string PendingHead,
    ImmutableArray<string> OrderedOids);
public record ReviewPlan(Guid Id, DateTimeOffset Confirmed, ImmutableArray<ReviewGroup> Groups);

public sealed class Store(string root)
{
    public string Home(Role role) => Path.Combine(root, role.ToString());
    public FileStream Lock()
    {
        Directory.CreateDirectory(root);
        return new(Path.Combine(root, "instance.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
    }

    public static void Save<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + "." + Guid.NewGuid() + ".tmp";
        try
        {
            using (var file = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write))
            {
                JsonSerializer.Serialize(file, value);
                file.Flush(true);
            }
            File.Move(tmp, path, true);
        }
        finally { File.Delete(tmp); }
    }

    public string SessionPath(Role role) => Path.Combine(Home(role), "session.json");
    public SyncSession? Pending(Role role)
    {
        var path = SessionPath(role);
        if (!File.Exists(path)) return null;
        var state = JsonSerializer.Deserialize<SyncSession>(File.ReadAllText(path));
        if (state == null || state.Role != role || state.Id == Guid.Empty || !Enum.IsDefined(state.Stage))
            throw new InvalidDataException();
        return state.Ended == null ? state : null;
    }

    public void Log(Role role, Guid id, Stage stage, Outcome result)
    {
        Directory.CreateDirectory(Home(role));
        File.AppendAllText(Path.Combine(Home(role), "events.log"),
            $"{DateTimeOffset.UtcNow:O} {id} {stage} {result}\n");
    }
}

public record Adapter(string Id, NetworkInterfaceType Type, OperationalStatus Status, string[] Addresses)
{
    public static Adapter[] Snapshot() => NetworkInterface.GetAllNetworkInterfaces()
        .Select(n => new Adapter(n.Id, n.NetworkInterfaceType, n.OperationalStatus,
            n.GetIPProperties().UnicastAddresses.Select(a => a.Address.ToString()).ToArray())).ToArray();
}

public sealed class GitOperationException(string message) : IOException(message);

public class GitRunner(bool isolated = false, bool https = false, string? alternate = null, string? input = null)
{
    public int ExitCode { get; private set; }
    public bool CaptureStatus { get; init; }
    // Cancellation takes effect between commands. Never interrupt a write in progress.
    public async Task<string> Run(string cwd, CancellationToken stop, params string[] args)
    {
        var info = new ProcessStartInfo("git")
        {
            WorkingDirectory = cwd, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = input != null, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        foreach (var key in info.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            info.Environment.Remove(key);
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        if (isolated)
        {
            info.Environment["GIT_OPTIONAL_LOCKS"] = "0";
            info.Environment["GIT_NO_LAZY_FETCH"] = "1";
            info.Environment["GIT_NO_REPLACE_OBJECTS"] = "1";
            if (alternate != null) info.Environment["GIT_ALTERNATE_OBJECT_DIRECTORIES"] = alternate;
            info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            info.Environment["GIT_CONFIG_GLOBAL"] = "NUL";
            info.Environment["GIT_ALLOW_PROTOCOL"] = https ? "https" : "file";
            info.Environment["GIT_CONFIG_COUNT"] = "1";
            info.Environment["GIT_CONFIG_KEY_0"] = "http.followRedirects";
            info.Environment["GIT_CONFIG_VALUE_0"] = "false";
            info.Environment["GIT_AUTHOR_NAME"] = "测试作者";
            info.Environment["GIT_AUTHOR_EMAIL"] = "author@example.invalid";
            info.Environment["GIT_COMMITTER_NAME"] = "Reviewer";
            info.Environment["GIT_COMMITTER_EMAIL"] = "review@example.invalid";
            info.Environment["GIT_AUTHOR_DATE"] = "2026-01-01T10:00:00+0800";
            info.Environment["GIT_COMMITTER_DATE"] = "2026-01-01T02:01:00+0000";
        }
        stop.ThrowIfCancellationRequested();
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        if (input != null)
        {
            await process.StandardInput.BaseStream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(input));
            process.StandardInput.Close();
        }
        await process.WaitForExitAsync();
        await errors;
        ExitCode = process.ExitCode;
        if (!CaptureStatus && ExitCode != 0) throw new GitOperationException($"Git 操作失败（{process.ExitCode}）");
        return (await output).TrimEnd();
    }
}



