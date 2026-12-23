using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using GitBridge;

partial class ProjectViews
{
    static string Shorten(string text, int max = 40) => text.Length > max ? text[..max] + "…" : text;
    static void Copy(string oid)
    {
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            Path.Combine(Environment.SystemDirectory, "clip.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true
        })!;
        process.StandardInput.Write(oid);
        process.StandardInput.Close();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new IOException();
    }

    void Query<T>(Func<CancellationToken, Task<T>> read, Action<T> show, Action cancel)
    {
        var source = new CancellationTokenSource();
        var dispatcher = Application.Current!.Dispatcher!;
        Page("读取本机提交", Button("取消", () => { source.Cancel(); cancel(); }));
        _ = Task.Run(async () =>
        {
            try
            {
                var data = await read(source.Token);
                dispatcher.BeginInvoke(() => { if (!source.IsCancellationRequested) { try { show(data); } catch(Exception e) { Error(e,cancel); } } });
            }
            catch (Exception error)
            {
                dispatcher.BeginInvoke(() =>
                {
                    if (!source.IsCancellationRequested)
                        Page("明细暂不可用", Text(error is InvalidDataException ? error.Message : "请检查本机对象是否完整。"),
                            Row(Button("重试", () => Query(read, show, cancel)), Button("返回", cancel)));
                });
            }
        });
    }

    void Browse(Changes change, string title, string[] ids, Action backTo, int offset = 0, string? head = null)
    {
        var reader = new History(change.Repo, change.Alternate);
        void Open(CommitInfo info)
        {
            var content=window.Content;
            var caption=window.Title;
            Detail(reader,info,()=>{window.Title(caption);window.Content=content;});
        }
        Query(async stop =>
        {
            var page = head == null ? ids.Skip(offset).Take(51).ToArray() : await reader.Page(head, offset, stop);
            return (Rows: await reader.Commits(change.Id, page.Take(50).ToArray(), stop), Next: page.Length > 50);
        }, page =>
        {
            var controls = new List<Element> { Button("返回", backTo) };
            if (offset > 0) controls.Add(Button("上一页", () => Browse(change,title,ids,backTo,offset-50,head)));
            if (page.Next) controls.Add(Button("下一页", () => Browse(change,title,ids,backTo,offset+50,head)));
            controls.Add(Text($"第 {offset / 50 + 1} 页"));
            Page(Shorten(change.Name, 14) + " · " + title, [Row(controls.ToArray()),
                ..page.Rows.Select(r => Button($"{r.Short}    {Shorten(r.Info.Title,22)}    {Shorten(r.Info.Author.Name,8)}    {r.Info.Committer.Time.ToLocalTime():MM-dd HH:mm}",
                    () => Open(r.Info)))]);
        }, backTo);
    }

    void Detail(History reader, CommitInfo info, Action backTo)
    {
        Query(stop => reader.Diff(info, stop), files =>
        {
            string Who(Signature s) => $"{s.Name} <{s.Email}>   {s.Time:yyyy-MM-dd HH:mm:ss zzz}";
            var copy = Text("");
            string Status(FileChange f) => f.Status[0] switch
            {
                'A' => "新增", 'D' => "删除", 'R' => "重命名", 'M' => "修改", _ => f.Status
            };
            Page("提交详情", [
                Row(Button("返回列表", backTo), Button("复制完整 ID", () => { Copy(info.Oid); copy.Text = "已复制"; }), copy),
                Text(info.Oid), ..info.Parents.Select(p => Text("父提交  " + p)),
                Text("作者      " + Who(info.Author)), Text("提交者  " + Who(info.Committer)),
                ..info.Message.TrimEnd('\r','\n').Split('\n').Select(line => Text(line.TrimEnd('\r'))),
                Text((info.Parents.Length switch { 0 => "根提交 · 与空树比较", 1 => "与父提交比较", _ => "合并提交 · 与第一父提交比较" }) +
                    $"    {files.Length} 个文件    文本 +{files.Sum(f=>f.Added ?? 0)}  −{files.Sum(f=>f.Deleted ?? 0)}").Bold(),
                ..files.Select(f => Text($"{Status(f)}   {(f.Added == null ? "二进制 —" : $"+{f.Added} −{f.Deleted}")}   " +
                    (f.OldPath == null ? "" : f.OldPath + " → ") + f.Path))]);
        }, backTo);
    }

    void Ranges(Changes changes, Action backTo)
    {
        void Return() => Ranges(changes, backTo);
        var rows = new List<Element> { Button("返回", backTo) };
        if (changes.Unique.Length > 0)
            rows.Add(Button($"本轮新增 · 去重后 {changes.Unique.Length}", () => Browse(changes,"本轮新增",changes.Unique,Return)));
        foreach (var b in changes.Branches)
        {
            rows.Add(Text(b.Branch + "    " + b.Summary).Bold());
            if (b.Added.Length > 0) rows.Add(Button($"新增 {b.Added.Length}", () => Browse(changes,"新增提交",b.Added,Return)));
            if (b.Removed.Length > 0) rows.Add(Button($"原分支不再包含 {b.Removed.Length}", () => Browse(changes,"原分支提交",b.Removed,Return)));
            rows.Add(Button("查看分支历史", () => Browse(changes,"分支历史",[],Return,head:b.To)));
        }
        Page(changes.Name, rows.ToArray());
    }

    void Prepared(Snapshots sync, Batch batch)
    {
        Page("快照已就绪", [Text($"{batch.Items.Length} 个项目   ·   {batch.Items.Sum(i=>i.Bytes):N0} 字节   ·   选择项目查看本轮获取"),
            ..sync.PreparedChanges.Select(c => Button($"{c.Name}    {c.Summary}", () => Ranges(c, () => Prepared(sync,batch)))),
            Button("返回首页", back)]);
    }

    void Review(Snapshots sync, Plan[] plans,bool exceptions=false)
    {
        void Return() => Review(sync,plans,exceptions);
        var issues=plans.Where(p=>!p.CanImport || p.Local is {Added.Length:>0,Removed.Length:>0}).ToArray();
        var shown=exceptions?issues:plans;
        var rows = new List<Element>{Text($"{plans.Select(p=>p.Item.Id).Distinct().Count()} 个项目    上游独有 {plans.Sum(p=>p.Local?.Added.Length??0)}    本地独有 {plans.Sum(p=>p.Local?.Removed.Length??0)}")};
        if(issues.Length>0) rows.Add(Button(exceptions?"显示全部":$"仅看异常 {issues.Length}",()=>Review(sync,plans,!exceptions)));
        foreach (var p in shown)
        {
            var c = p.Changes;
            rows.Add(Text(c.Name + (p.State == null ? "" : "  /  " + p.State.Branch) + "    " + p.Message).Bold());
            if (Directory.Exists(p.Target) && !p.Advance && p.Local?.Removed.Length>0)
                rows.Add(Button("打开项目目录",()=>System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ProjectFiles.Local(p.Target)){UseShellExecute=true})));
            if (c.Branches.Length == 0) continue;
            var buttons = new List<Element> { Button("快照 · " + c.Summary, () => Ranges(c,Return)) };
            if (p.Local is { } d)
            {
                if (d.Added.Length > 0) buttons.Add(Button($"上游独有 {d.Added.Length}", () => Browse(c,"上游独有",d.Added,Return)));
                if (d.Removed.Length > 0) buttons.Add(Button($"本地独有 {d.Removed.Length}", () => Browse(c,"本地独有",d.Removed,Return)));
            }
            rows.Add(Row(buttons.ToArray()));
            if (p.Bind) rows.Add(Button("核对已有仓库", () =>
            {
                var code = new TextBox().Width(160);
                Page("确认项目对应关系", [
                    Text($"{c.Name}   {c.Id:N}"), Text(p.Target), Text("共同基线  " + p.Common),
                    Text($"当前分支  {p.State!.Branch}    本地独有 {p.Local!.Removed.Length}    远端名称  {p.State.Remotes}"),
                    Text("HEAD  " + p.State.Head), Text(p.State.Block == "" ? "工作区干净" : p.State.Block),
                    Text("请核对来源和路径，输入项目 ID 前 8 位。仅保存绑定，不更新代码。"), code,
                    Row(Button("取消",Return),Button("使用已有仓库", () => {
                        var value = code.Text.Trim();
                        Work(async () => { await sync.Bind(p,value); return true; }, _ => Client());
                    }))]);
            }));
        }
        var ready = shown.Where(p => p.CanImport && (p.State==null || p.Advance || p.Changes.Branches.Any(b=>b.From!=b.To))).ToArray();
        if (ready.Length > 0)
        {
            var dispatcher = Application.Current!.Dispatcher!;
            rows.Add(Button($"确认获取 {ready.Length} 个项目", () => Work(async () =>
            {
                var results = new List<string>();
                var failed=new List<Plan>();
                foreach (var p in ready)
                {
                    if(stopping) {results.Add("已停止后续获取");break;}
                    try
                    {
                        var result = await sync.Apply(p, msg => dispatcher.BeginInvoke(() => { if (progress != null) progress.Text = msg; }));
                        results.Add(p.Changes.Name + "    " + (p.Advance || p.State==null ? "本地已更新 · " : "") + result);
                    }
                    catch (Exception e)
                    {
                        failed.Add(p);
                        new Journal(store,Role.Client).Failure(p,"获取",Failure(e));
                        results.Add(p.Changes.Name + "    " + (e is InvalidDataException ? e.Message : "未完成，请核对仓库状态后重新预览"));
                        if(Storage.Stop(e)){results.Add("已暂停后续项目，请检查连接和空间。");break;}
                    }
                }
                return (results,failed);
            }, r => Page("获取结果", [..r.results.Select(Text),
                ..(r.failed.Count==0?Array.Empty<Button>():new[]{Button("仅重新检查失败项",()=>Refresh(r.failed.ToArray()))}),
                Button("返回清单",Client)]),true,"获取")));
        
        }
        void Refresh(Plan[] selection)
        {
            var next=new Snapshots(store);
            Work(async ()=>{
                var fresh=new List<Plan>();
                foreach(var p in selection) fresh.AddRange(await next.Preview(p.Session,p.Item.Id));
                return fresh.ToArray();
            },items=>Review(next,items));
        }
        if(plans.Length>0) rows.Add(Button("重新检查",()=>Refresh(plans)));
        else rows.Add(Text("尚未选择项目。"));
        rows.Add(Button("返回清单",Client));
        Page(ready.Length==0?"本轮摘要":"核对更新", rows.ToArray());
    }
}

