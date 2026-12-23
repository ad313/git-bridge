using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using GitBridge;

partial class ProjectViews
{
    readonly Delivery delivery = new(store);
    static string Route(Ticket t) => $"{t.Name}    {t.Data.SourceBranch} → {t.Data.TargetBranch}";
    static Changes Context(Ticket t) => new(t.Data.RepoId,t.Name,t.Repo,[]);
    static string Failure(Exception e) => e is InvalidDataException ? e.Message : "操作未完成，请检查仓库和本轮收件状态。";

    void Outgoing(Plan[] plans)
    {
        Work(async () =>
        {
            var rows = new List<(Plan,Offer?)>();
            foreach (var plan in plans) rows.Add((plan,await delivery.Preview(plan)));
            return rows;
        }, data =>
        {
            var inputs = data.Where(x=>x.Item2!=null).Select(x=>x.Item2!).ToDictionary(o=>o,
                o=>new CheckBox { IsChecked=!o.Cross }.Content($"{o.Plan.Changes.Name}    {o.Plan.State!.Branch} → {o.Target}"));
            void Show()
            {
                var body = new List<Element> { Text("交接只送达收件箱。台式机复核后才能更新上游。") };
                foreach (var (p,offer) in data)
                {
                    if (offer==null)
                    {
                        var reason = p.State==null && p.CanImport ? "请先获取" :
                            p.Local?.Removed.Length==0 && p.Local.Added.Length==0 ? "没有本地新增" :
                            p.Message.Contains("领先") ? "没有获准的快进目标，请核对规则和分支" : p.Message;
                        body.Add(Text(p.Changes.Name+"    "+reason));
                        continue;
                    }
                    body.Add(inputs[offer]);
                    var local = p.Local!.Removed;
                    var buttons = new List<Element>
                    {
                        Button($"本地新增 {local.Length}",()=>Browse(p.Changes,"本地新增",local,Show)),
                        Button($"目标将收到 {offer.All.Length}",()=>Browse(p.Changes,"目标全部提交",offer.All,Show))
                    };
                    if (offer.Existing.Length>0)
                        buttons.Add(Button($"含源分支已有 {offer.Existing.Length}",()=>Browse(p.Changes,"源分支已有",offer.Existing,Show)));
                    body.Add(Row(buttons.ToArray()));
                    if (offer.Cross) body.Add(Text("跨分支须单独勾选，确认后交接目标范围内的全部提交。"));
                }
                if (inputs.Count>0) body.Add(Button("确认交接所选",()=>
                {
                    var selected = inputs.Where(k=>k.Value.IsChecked==true).Select(k=>k.Key).ToArray();
                    if (selected.Length==0) return;
                    Work(async () =>
                    {
                        var results = new List<string>();
                        var failed = new List<Plan>();
                        foreach (var o in selected)
                        {
                            if(stopping) { results.Add("已停止后续交接"); break; }
                            try
                            {
                                var receipt = await delivery.Send(o,true);
                                results.Add($"{o.Plan.Changes.Name}    已交接，待台式机处理 · {receipt.Commits.Length} 个提交");
                            }
                            catch (Exception e)
                            {
                                failed.Add(o.Plan);
                                new Journal(store,Role.Client).Failure(o.Plan,"交接",Failure(e));
                                results.Add(o.Plan.Changes.Name+"    "+Failure(e));
                                if(Storage.Stop(e)) {results.Add("传输已暂停，请检查空间、权限和连接。");break;}
                            }
                        }
                        return (results,failed);
                    }, r=>Page("交接结果",[..r.results.Select(Text),
                        ..(r.failed.Count==0?Array.Empty<Button>():new[]{Button("仅复核失败项",()=>Work(async ()=>{
                            var next=new Snapshots(store);
                            var fresh=new List<Plan>();
                            foreach(var p in r.failed) fresh.AddRange(await next.Preview(p.Session,p.Item.Id));
                            return fresh.ToArray();
                        },Outgoing))}),Button("返回首页",back)]),true,"交接");
                }));
                body.Add(Button("返回清单",ClientSend));
                Page("核对交接",body.ToArray());
            }
            Show();
        });
    }

    public void ServerInbox()
    {
        var open = delivery.Book.Tasks.Count(t=>t.Open);
        Page("收件与推送",Text($"待处理 {open} 组。封存后本轮停止接收新交接。"),
            Button("结束接收并复核",()=>Work(async () =>
            {
                var messages = await delivery.Receive();
                return (messages, reviews: await delivery.ReviewAll());
            }, result=>ReviewTickets(result.reviews,result.messages),stage:"收件复核")),
            Row(Button("查看历史",()=>Timeline(Role.Server)),Button("返回首页",back)));
    }

    void ReviewTickets(Review[] reviews,string[] messages)
    {
        var inputs = reviews.Where(r=>r.Allowed).ToDictionary(r=>r,r=>new CheckBox
            { IsChecked=r.Item.Data.SourceBranch==r.Item.Data.TargetBranch }.Content(Route(r.Item)));
        void Show()
        {
            var body = new List<Element>();
            body.AddRange(messages.Select(Text));
            if (reviews.Length==0) body.Add(Text("没有待复核的交接。"));
            foreach (var r in reviews)
            {
                var t = r.Item;
                body.Add(r.Allowed ? inputs[r] : Text(Route(t)).Bold());
                body.Add(Text($"{r.Message}    ·    {t.Source}"));
                var buttons = new List<Element>
                {
                    Button($"目标全部 {t.Commits.Length}",()=>Browse(Context(t),"复核提交",t.Oids,Show))
                };
                if (t.Existing.Length>0)
                    buttons.Add(Button($"源已有 {t.Existing.Length}",()=>Browse(Context(t),"源分支已有",t.Existing,Show)));
                if (t.Open && !t.Locked && delivery.Book.Tasks.Any(a=>a.Id==t.Id && a.Open))
                {
                    var newer = reviews.LastOrDefault(q=>q.Item.Key==t.Key && q.Item.Data.RepoId==t.Data.RepoId &&
                        q.Item.Id!=t.Id && !q.Item.Locked);
                    if (newer!=null && Array.IndexOf(reviews,newer)>Array.IndexOf(reviews,r))
                        buttons.Add(Button("比较新任务",()=>Work(()=>delivery.Compare(t.Id,newer.Item.Id),c=>Replacement(c,Show))));
                    buttons.Add(Button("取消任务",()=>Page("取消未发送任务？",Text(Route(t)),
                        Text($"{t.Commits.Length} 个提交将不再排队。保留本地代码和记录。"),
                        Row(Button("保留",Show),Button("确认取消",()=>{delivery.Cancel(t.Id);ServerInbox();})))));
                }
                body.Add(Row(buttons.ToArray()));
            }
            if (inputs.Count>0)
            {
                body.Add(Text("请核对目标。按整组推送，跨分支需单独勾选。"));
                body.Add(Button("确认推送所选组",()=>
                {
                    var choices=inputs.Where(k=>k.Value.IsChecked==true).Select(k=>k.Key).ToArray();
                    if (choices.Length==0) return;
                    Work(()=>delivery.Push(choices,()=>stopping),results=>Page("推送结果",[..results.Select(Text),
                        Row(Button("查看历史",()=>Timeline(Role.Server)),Button("返回首页",back))]),true,"推送");
                }));
            }
            body.Add(Button("重新检查",()=>Work(delivery.ReviewAll,fresh=>ReviewTickets(fresh,[]))));
            body.Add(Button("返回收件",ServerInbox));
            Page("复核推送",body.ToArray());
        }
        Show();
    }

    void Replacement(Conflict c,Action cancel)
    {
        void Show()=>Replacement(c,cancel);
        var body = new List<Element> { Text(Route(c.Old)),Text("原任务  "+c.Old.Data.TipOid),
            Text("新任务  "+c.New.Data.TipOid) };
        if(c.OnlyOld.Length>0) body.Add(Button($"原任务独有 {c.OnlyOld.Length}",()=>Browse(Context(c.Old),"原任务独有",c.OnlyOld,Show)));
        if(c.OnlyNew.Length>0) body.Add(Button($"新任务独有 {c.OnlyNew.Length}",()=>Browse(Context(c.New),"新任务独有",c.OnlyNew,Show)));
        body.Add(Text(c.OnlyOld.Length==0 ? "新任务包含原提交，替代后仍需复核。" : "新任务不包含全部原提交，替代可能遗漏改动。"));
        body.Add(Row(Button("保留两项",cancel),Button(c.OnlyOld.Length==0 ? "确认替代" : "接受遗漏风险并替代",
            ()=>Work(async ()=>{await delivery.Replace(c,true);return true;},_=>ServerInbox()))));
        Page("核对任务替代",body.ToArray());
    }

}
