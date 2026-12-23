using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using GitBridge;

partial class ProjectViews(Window window, Store store, Action back)
{
    readonly ServerProjects server = new(store);
    readonly ClientProjects client = new(store);
    static Label Text(string label) => new Label { TextWrapping=TextWrapping.Wrap }.Text(label).FontSize(14);
    static StackPanel Row(params Element[] controls) =>
        new StackPanel { Orientation = Orientation.Horizontal }.Spacing(10).Children(controls);
    static ComboBox Select(string[] options, string current, int width)
    {
        var box = new ComboBox().ItemsSource(ItemsView.Create(options)).Width(width);
        box.SelectedIndex = Array.IndexOf(options, current);
        return box;
    }
    void Page(string title, params Element[] body)
    {
        window.Title("Git Bridge 3  ·  " + title);
        window.Content = new ScrollViewer().Content(new Border().Padding(24).Child(
            new StackPanel().Spacing(14).Children([new Label().Text(title).FontSize(22).Bold(), ..body])));
    }
    void Error(Exception e, Action retry) => Page("请检查项目设置",
        Text(e is InvalidDataException ? e.Message : "操作失败，请检查仓库地址、网络和目录权限。"), Button("返回", retry));
    Button Button(string label, Action click) => new Button().Content(label).Padding(12, 7).OnClick(() =>
    {
        try { click(); }
        catch (Exception e) { Error(e, back); }
    });
    Label? progress;
    volatile bool stopping;
    public string ResumePath(Role role)=>Path.Combine(store.Home(role),"interrupted.json");
    public bool Resume(Role role)
    {
        var path=ResumePath(role);
        if(!File.Exists(path)) return false;
        var stage=ProjectFiles.Read(path,"未知操作");
        void Check()
        {
            if(role==Role.Server)
            {
                if(stage=="准备快照") Server();
                else if(stage=="收件复核") ServerInbox();
                else Work(delivery.ReviewAll,reviews=>{
                    if(!delivery.Book.Tasks.Any(t=>t.Locked)) File.Delete(path);
                    ReviewTickets(reviews,["已重新核对台账，未重复推送。"]);
                });
            }
            else ClientList(stage=="交接");
        }
        Page("恢复上次操作",Text(stage+" 未正常结束，请先核对本机状态。"),
            Text("保留已有文件和回执。推送结果未知时只复核，禁止直接重发。"),
            Row(Button("重新检查",Check),Button("同步历史",()=>Timeline(role)),
                Button("已知悉，返回首页",()=>{File.Delete(path);back();})));
        return true;
    }
    
    async void Work<T>(Func<Task<T>> task, Action<T> done,bool cancelable=false,string? stage=null)
    {
        var dispatcher = Application.Current!.Dispatcher!;
        progress = Text("正在读取 Git 数据，请稍候…");
        stopping=false;
        if(cancelable) Page("正在处理",progress,Button("停止后续操作",()=>{stopping=true;progress.Text="正在完成当前项…";}));
        else Page("正在处理", progress);
        try
        {
            var path=ResumePath(stage is "获取" or "交接" ? Role.Client : Role.Server);
            if(stage!=null) Store.Save(path,stage);
            var result = await Task.Run(task);
            if(stage!=null && !(stage=="推送" && delivery.Book.Tasks.Any(t=>t.Locked))) File.Delete(path);
            dispatcher.BeginInvoke(() => { try { done(result); } catch (Exception e) { Error(e, back); } });
        }
        catch (Exception e) { dispatcher.BeginInvoke(() => Error(e, back)); }
    }
    string? Folder(string title) => FileDialog.SelectFolder(new FolderDialogOptions { Owner = window, Title = title });

    readonly Dictionary<Guid, bool> pending = new();
    public void Server()
    {
        var projects = server.All;
        var enabled = projects.Select(p => new CheckBox { IsChecked = pending.GetValueOrDefault(p.Id, p.Enabled) }.Content(p.Name).Width(205)).ToArray();
        void Remember()
        {
            for (var i = 0; i < projects.Length; i++) pending[projects[i].Id] = enabled[i].IsChecked == true;
        }
        void Open(string source, Project? old)
        {
            Remember();
            Work(() => server.Probe(source), r => Edit(r, old));
        }
        var rows = projects.Select((p, i) => Row(enabled[i], Text(p.DefaultBranch).Width(120),
            Button("编辑", () => Open(p.Source, p)), Button("移除", () => { Remember(); Page("移除 " + p.Name + "？", [
                Text("只移除项目配置，保留仓库和本地文件。"),
                Row(Button("取消", Server), Button("确认移除", () =>
                {
                    server.Write(projects.Where(x => x.Id != p.Id).ToArray());
                    Server();
                }))]); }))).ToArray();
        void Apply()
        {
            server.Write(projects.Select((p, i) => p.Enabled == (enabled[i].IsChecked == true)
                ? p : p with { Enabled = !p.Enabled, Revision = p.Revision + 1 }).ToArray());
        }
        Page("仓库管理", [Row(Button("＋ 添加本地仓库", () =>
        {
            if (Folder("选择本机 Git 仓库") is { Length: > 0 } path) Open(path, null);
        }), Button("＋ GitHub 仓库", () =>
        {
            Remember();
            var url = new TextBox().Width(450);
            Page("添加公开仓库", Text("输入 GitHub HTTPS 地址，无需登录。"), url,
                Row(Button("读取分支", () =>
                {
                    if (!ServerProjects.IsGitHub(url.Text.Trim())) throw new InvalidDataException("请输入 https://github.com/所有者/仓库.git");
                    Open(url.Text.Trim(), null);
                }), Button("取消", Server)));
        }), Button("返回首页", back)), Text("勾选要准备的项目。生成预览或快照时保存选择。"),
            ..rows, Button("准备完整快照", () =>
            {
                Remember();
                Page("确认获取范围", [Text("快照包含所列分支的完整历史、文件和作者信息，仅存本机。"),
                    ..projects.Where(p => pending[p.Id]).Select(p => Text(p.Name + "  ·  " + string.Join("、", p.Branches.Select(b => b.Name)))),
                    Row(Button("确认准备", () =>
                    {
                        Apply();
                        var sync = new Snapshots(store);
                        Work(sync.Prepare, batch => Prepared(sync, batch),stage:"准备快照");
                    }), Button("取消", Server))]);
            }), Button("仅生成清单预览", () =>
            {
                Apply();
                Work(async () => { await server.Prepare(); return true; },
                    _ => Page("清单已就绪", Text("切换到笔记本即可查看。预览仅含项目信息，没有代码文件。"), Button("返回首页", back)));
            })]);
    }

    void Edit(Candidate remote, Project? old)
    {
        var name = new TextBox { Text = old?.Name ?? remote.Name }.Width(275);
        var head = Select(remote.Branches, old?.DefaultBranch ?? remote.Head, 230);
        var options = new[] { "仅获取" }.Concat(remote.Branches.Select(b => "写入 " + b)).ToArray();
        var rows = remote.Branches.Select(b =>
        {
            var rule = old?.Branches.SingleOrDefault(r => r.Name == b);
            var download = new CheckBox { IsChecked = old == null ? b == remote.Head : rule != null }.Content(b).Width(175);
            var protect = new CheckBox { IsChecked = rule?.Protected ?? (b is "main" or "master") }.Content("保护");
            var target = Select(options, rule?.Target == null ? options[0] : "写入 " + rule.Target, 175);
            return (b, download, protect, target);
        }).ToArray();
        var error = Text("");
        Page(old == null ? "添加仓库" : "编辑仓库", [
            Text(remote.Source), Row(Text("项目名称"), name), Row(Text("默认分支"), head),
            Text("勾选允许获取的分支。保护分支不能作为写入目标。"),
            ..rows.Select(r => Row(r.download, r.target, r.protect)), error,
            Row(Button("保存", () =>
            {
                try
                {
                    if (head.SelectedIndex < 0) throw new InvalidDataException("请选择默认分支。");
                    var rules = rows.Where(r => r.download.IsChecked == true).Select(r => new BranchRule(r.b,
                        r.target.SelectedIndex > 0 ? remote.Branches[r.target.SelectedIndex - 1] : null,
                        r.protect.IsChecked == true)).ToArray();
                    server.Save(remote, new Project(old?.Id ?? Guid.NewGuid(), remote.Source, name.Text.Trim(),
                        0, old?.Enabled ?? true, remote.Branches[head.SelectedIndex], rules));
                    Server();
                }
                catch (InvalidDataException e) { error.Text = e.Message; }
            }), Button("取消", Server))]);
    }

    public void Client() => ClientList(false);
    public void ClientSend() => ClientList(true);
    void ClientList(bool send)
    {
        var projects = client.Discover();
        var bindings = client.Merge(projects);
        var root = new TextBox { Text = client.Settings.Root }.Width(340);
        var checks = projects.Select(p =>
        {
            var binding = bindings.Single(b => b.Id == p.Id);
            return new CheckBox { IsChecked = binding.Selected }.Content($"{Shorten(p.Name, 16)}   ·   {Shorten(p.DefaultBranch, 14)}").Width(265);
        }).ToArray();
        var folders = projects.ToDictionary(p => p.Id, p => new TextBox { Text = bindings.Single(b => b.Id == p.Id).Folder }.Width(205));
        var entries = projects.Select((p,i) => Row(checks[i], Text("目录"), new Snapshots(store).Link(p.Id) == null ?
            (Element)folders[p.Id] : Text(folders[p.Id].Text))).ToArray();
        var status = Text(projects.Length == 0 ? "暂无项目，请在台式机生成清单预览。" : "新项目默认不选。保存选择不会下载代码。");
        var batch = ProjectFiles.Read(Snapshots.Index(store), new Batch(Guid.Empty, []));
        if (batch.Session != Guid.Empty) status.Text = "先核对更新。已有仓库需绑定，同名落后分支可安全快进。";
        Action save = () => client.Save(root.Text, projects, projects.Where((p, i) => checks[i].IsChecked == true).Select(p => p.Id).ToArray(),
            folders.ToDictionary(k => k.Key, k => k.Value.Text));
        if (send) status.Text = batch.Session == Guid.Empty ? "暂无可用快照，请在台式机准备完整快照。" : "只交接干净工作区中已提交的更改，请先核对目标。";
        CancellationTokenSource? preview=null;
        var dispatcher=Application.Current!.Dispatcher!;
        void Summary()
        {
            preview?.Cancel();
            var ids=projects.Where((p,i)=>checks[i].IsChecked==true).Select(p=>p.Id).ToHashSet();
            var selected=batch.Items.Where(i=>ids.Contains(i.Id)).ToArray();
            status.Text=ids.Count==0 ? "请选择需要同步的项目。" :
                $"已选 {ids.Count} 项 · 快照 {selected.Sum(i=>i.Bytes)/1048576d:N2} MiB · {selected.Sum(i=>i.Tips.Count)} 个分支";
            if(selected.Length==0 || root.Text=="") return;
            var stop=(preview=new()).Token;
            var path=root.Text;
            var names=folders.ToDictionary(k=>k.Key,k=>k.Value.Text);
            var page=window.Content;
            void Report(string message)=>dispatcher.BeginInvoke(()=>{
                if(!stop.IsCancellationRequested && page==window.Content && path==root.Text &&
                    folders.All(k=>names[k.Key]==k.Value.Text)) status.Text=message;
            });
            _=Task.Run(async ()=>{
                try
                {
                    await Task.Delay(450,stop);
                    var proposed=client.Selection(path,projects,ids.ToArray(),names);
                    var plans=await new Snapshots(store).PreviewSelection(batch.Session,null,proposed,stop);
                    var upstream=plans.Sum(p=>p.Local?.Added.Length??0);
                    var local=plans.Sum(p=>p.Local?.Removed.Length??0);
                    Report($"已选 {plans.Length} 项 · 首次 {plans.Count(p=>p.State==null && p.CanImport)} · 上游独有 {upstream} · 本地独有 {local} · 需检查 {plans.Count(p=>!p.CanImport)}");
                }
                catch(OperationCanceledException) { }
                catch(Exception e) { Report(Failure(e)); }
            });
        }
        foreach(var check in checks) check.CheckedChanged+=_=>Summary();
        var fetch = Button(send ? "预览交接" : "仅获取 · 预览更新", () =>
        {
            if(!checks.Any(c=>c.IsChecked==true)){Summary();return;}
            preview?.Cancel();
            save();
            var sync = new Snapshots(store);
            Work(() => sync.Preview(batch.Session), plans => { if (send) Outgoing(plans); else Review(sync,plans); });
        });
        Page(send ? "交接本地提交" : "笔记本  ·  本机清单", [Row(root, Button("选择工作根", () =>
        {
            if (Folder("选择代码工作根") is { Length: > 0 } path) root.Text = path;
        })), status, ..entries, ..(batch.Session == Guid.Empty ? Array.Empty<Button>() : new[] { fetch }), Row(Button("保存选择", () =>
        {
            try
            {
                save();
                Summary();
            }
            catch (InvalidDataException e) { status.Text = e.Message; }
        }), Button("返回首页", ()=>{preview?.Cancel();back();}))]);
    }
}









