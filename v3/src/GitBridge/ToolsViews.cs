using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using GitBridge;

partial class ProjectViews
{
    public void Timeline(Role role) => Query(stop=>Task.FromResult(new Journal(store,role).Read(stop)),all=>
    {
        var search=new TextBox().Width(240);
        var fields=new[]{"项目","分支","方向","状态","起始日期 yyyy-MM-dd"};
        var filters=fields.Select(_=>new TextBox().Width(195)).ToArray();
        var advanced=false;
        void Show(int offset=0)
        {
            var f=filters.Select(x=>x.Text.Trim()).ToArray();
            DateTime? since=null;
            if(f[4]!="")
            {
                if(!DateTime.TryParseExact(f[4],"yyyy-MM-dd",null,System.Globalization.DateTimeStyles.None,out var date))
                { Page("日期格式有误",Button("返回修改",()=>{filters[4].Text="";Show();})); return; }
                since=date;
            }
            var items=all.Where(a=>a.Matches(search.Text.Trim(),f[0],f[1],f[2],f[3],since)).ToArray();
            var rows=new List<Element>{Row(search,Button("搜索",()=>Show()),Button("筛选",()=>{advanced=!advanced;Show();}),Button("首页",back)),
                Text("搜索注释、作者或 ID   ·   仅显示本机记录")};
            if(advanced)
            {
                for(int i=0;i<f.Length;i++) rows.Add(Row(Text(fields[i]).Width(170),filters[i]));
                rows.Add(Row(Button("应用",()=>Show()),Button("清空",()=>{foreach(var box in filters)box.Text=""; search.Text="";Show();})));
            }
            if(items.Length==0) rows.Add(Text("暂无匹配记录。旧版本或清理前的历史可能不完整。"));
            foreach(var a in items.Skip(offset).Take(30))
            {
                void Return()=>Show(offset);
                var query=search.Text.Trim();
                var matches=a.Entries.Where(c=>query.Length!=0 && $"{c.Oid} {c.Author.Name} {c.Author.Email} {c.Message}".Contains(query,StringComparison.OrdinalIgnoreCase)).ToArray();
                var entries=matches.Length>0?matches:a.Entries;
                void List(int start=0)
                {
                    List<Element> body=[Button("返回历史",Return),Text(a.Name+"   "+a.Branch),Text(a.Status),
                        Text($"会话 {a.Session:N}"),Text("记录 "+a.Id),..a.Timeline.Where(x=>x!="").Select(Text)];
                    if(matches.Length>0)
                        body.Add(Button($"匹配 {matches.Length} 条 · 查看全部 {a.Entries.Length} 条",()=>{entries=a.Entries;matches=[];List();}));
                    if(a.Entries.Length==0) body.Add(Text("没有新增提交或摘要缺失。"));
                    if(start>0) body.Add(Button("上一页",()=>List(start-50)));
                    foreach(var c in entries.Skip(start).Take(50))
                        body.Add(Button($"{c.Oid[..8]}   {Shorten(c.Title,22)}   {Shorten(c.Author.Name,10)}",()=>
                        {
                            var content=window.Content;
                            void Resume(){window.Title("Git Bridge 3  ·  同步记录");window.Content=content;}
                            
                            Page("提交摘要",[Row(Button("返回列表",Resume),Button("文件详情",()=>{if(Directory.Exists(a.Repo)) Detail(new History(ProjectFiles.Local(a.Repo)),c,Resume); else Page("本机对象缺失",Text("保留的摘要仍可离线查询。"),Button("返回列表",Resume));}),
                                Button("复制 ID",()=>Copy(c.Oid))),Text(c.Oid),Text(c.Author.Name+"  "+c.Author.Time.ToLocalTime()),
                                ..c.Message.Split('\n').Select(Text),Text("文件详情需要本机仍保留相应对象。")]);
                        }));
                    if(start+50<entries.Length) body.Add(Button("下一页",()=>List(start+50)));
                    Page("同步记录",body.ToArray());
                }
                rows.Add(Button($"{a.Time.LocalDateTime:yy-MM-dd HH:mm}   {a.Direction}   {Shorten(a.Name,10)}   {Shorten(a.Branch,12)}   {a.Entries.Length} 条",()=>List()));
                rows.Add(Text(a.Status));
            }
            if(offset>0) rows.Add(Button("上一页",()=>Show(offset-30)));
            if(offset+30<items.Length) rows.Add(Button("下一页",()=>Show(offset+30)));
            Page("同步历史",rows.ToArray());
        }
        Show();
    },back);

    public void Manage(Role role,int days=0)
    {
        var storage=new Storage(store);
        static string Mb(long n)=>$"{n/1048576d:N2} MiB";
        Work(()=>Task.FromResult(storage.Scan(role,days)),data=>
        {
            var files=data.Candidates;
            void Confirm()
            {
                Page("核对清理内容",[Row(Button("取消",()=>Manage(role,days)),Button($"确认清理 {files.Length} 项",()=>
                    Work(()=>
                    {
                        var before=Storage.Free(store.Home(role));
                        var count=storage.Clean(role,days,files,()=>stopping);
                        return Task.FromResult((count,delta:Storage.Free(store.Home(role))-before));
                    },r=>Page("清理结果",Text($"已清理 {r.count} 项，跳过或未执行 {files.Length-r.count} 项"),
                        Text($"卷可用空间变化 {r.delta:N0} 字节（含其他进程影响）"),
                        Button("重新检查",()=>Manage(role,days))),true))),
                    ..files.SelectMany(c=>new[]{Text(c.Reason+"   "+Mb(c.Bytes)),Text(c.Path)})]);
            }
            Page("存储管理",[Row(Button("返回首页",back),Button("重新统计",()=>Manage(role,days))),
                Text($"数据卷可用 {Mb(data.Free)}    恢复预留 128 MiB"),
                ..(role==Role.Client && Directory.Exists(client.Settings.Root)?new[]{Text($"工作卷 {Path.GetPathRoot(client.Settings.Root)} 可用 {Mb(Storage.Free(client.Settings.Root))}")}:Array.Empty<Label>()),
                ..data.Sizes.Select(k=>Text(k.Key+"    "+Mb(k.Value))),
                Text($"保留 {data.Open} 组未决任务、当前快照和正式仓库。"),
                Button(days==0?"同时检查 90 天前的独立历史摘要":"保留全部历史摘要",()=>Manage(role,days==0?90:0)),
                files.Length>0 ? Button($"查看清理内容   {Mb(files.Sum(c=>c.Bytes))}",Confirm) : Text("暂无可安全清理的文件。")]);
        });
    }
}
