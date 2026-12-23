using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using GitBridge;
using System.Runtime.InteropServices;

class Program
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int MessageBoxW(IntPtr owner, string message, string title, uint flags);

    [STAThread]
    static void Main(string[] args)
    {
        try
        {
            var store = new Store(args is ["--sandbox", var key] && Guid.TryParseExact(key, "N", out _) ? Path.Combine(Path.GetTempPath(), "Bridge-" + key) : Path.Combine(Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData), "GitBridge", "v3"));
            using var guard = store.Lock();
            var window = new Window().Title("Git Bridge 3").Resizable(700, 520, 590, 445);
            var choice = Path.Combine(Path.GetDirectoryName(guard.Name)!, "role.json");
            void Show(string heading, string description, params Element[] actions)
            {
                window.Title("Git Bridge 3  ·  " + heading);
                var badge = new Label().Text("Git Bridge   /   V3 预览版").FontSize(14).Bold();
                badge.Foreground = Color.FromHex("#08756A");
                window.Content = new ScrollViewer().Content(new Border().Padding(32).Child(new StackPanel().Spacing(20).Children(
                    badge, new Label().Text(heading).FontSize(25).Bold(),
                    new Label().Text(description).FontSize(15),
                    new StackPanel().Spacing(12).Children(actions))));
            }
            Button ActionButton(string label, Action action)
            {
                var button = new Button().Content(label).Padding(16, 10).FontSize(15).OnClick(() =>
                {
                    try { action(); }
                    catch { MessageBoxW(IntPtr.Zero, "请检查本机数据目录和文件权限。", "Git Bridge", 16); }
                });
                button.CornerRadius = 7;
                return button;
            }
            void Choose() => Show("这台电脑用来做什么？", "选择后会记住本机角色，稍后可以切换。",
                ActionButton("台式机   ·   管理仓库和复核推送", () => Enter(Role.Server)),
                ActionButton("笔记本   ·   获取代码和交接提交", () => Enter(Role.Client)));
            var demo = (DemoExchange)Exchange.Open(store, simulate: true);
            void Simulate(Role role, Action operation)
            {
                try
                {
                    operation();
                    switch (demo.State?.Step)
                    {
                        case DemoStep.Published:
                            var name = demo.ReadCatalog();
                            Show("笔记本  ·  本地演示  2 / 3", $"已读取清单，发现「{name}」。仅传输合成文件。",
                                ActionButton("校验快照并回交测试文件", () => Simulate(role, () => demo.Upload(demo.Receipt()))),
                                ActionButton("结束演示", () => CancelDemo(role)));
                            break;
                        case DemoStep.Delivered:
                            Show("台式机  ·  本地演示  3 / 3", "笔记本已回交文件。请核对回执并清理本轮目录。",
                                ActionButton("核验回执并结束", () => Simulate(role, demo.Close)));
                            break;
                        case null when operation != (Action)demo.Close:
                            Enter(role);
                            break;
                        case null:
                            Show("本地演示完成", "快照和回执校验通过，已清理本轮文件。未连接网络。",
                                ActionButton("返回首页", () => Enter(role)));
                            break;
                        default:
                            CancelDemo(role);
                            break;
                    }
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    Show("演示已暂停", error is InvalidDataException
                        ? "文件或目录与预期不符。请检查演示目录，异常内容已保留。"
                        : "无法读写演示目录。请检查权限或文件占用后重试。",
                        ActionButton("重新检查会话", () => Enter(role)),
                        ActionButton("尝试安全清理", () => CancelDemo(role)));
                }
            }
            void CancelDemo(Role role)
            {
                try { demo.Recover(); Enter(role); }
                catch
                {
                    Show("已保留演示目录", "请检查额外文件、链接或内容变化，确认后重试。",
                        ActionButton("查看目录位置", () => MessageBoxW(IntPtr.Zero, store.Home(Role.Server), "本地模拟", 0)),
                        ActionButton("重新检查并清理", () => CancelDemo(role)));
                }
            }
            void Enter(Role role)
            {
                Directory.CreateDirectory(store.Home(role));
                Store.Save(choice, role);
                if (demo.State != null)
                {
                    Show("恢复本地演示", "上次演示尚未结束。可以继续，或清理已核实的演示文件。",
                        ActionButton("继续上次演示", () => Simulate(role, () => { })),
                        ActionButton("清理并返回", () => CancelDemo(role)));
                    return;
                }
                var views = new ProjectViews(window, store, () => Enter(role));
                if(views.Resume(role)) return;
                Show(role == Role.Server ? "台式机  ·  离线" : "笔记本  ·  离线",
                    role == Role.Server ? "准备代码快照，或核对笔记本交回的提交。" : "获取代码，或交接本地已提交的更改。",
                    ActionButton(role == Role.Server ? "仓库管理" : "查看本机清单", role == Role.Server ? views.Server : views.Client),
                    ActionButton(role == Role.Server ? "收件与推送" : "交接本地提交", role == Role.Server ? views.ServerInbox : views.ClientSend),
                    new StackPanel { Orientation=Orientation.Horizontal }.Spacing(12).Children(
                        ActionButton("同步历史",()=>views.Timeline(role)),ActionButton("存储管理",()=>views.Manage(role))),
                    ActionButton("开始本地演示   ·   准备示例清单", () => Simulate(role, demo.Connect)),
                    ActionButton("切换设备角色", Choose));
            }
            void Recover()
            {
                var pending=Enum.GetValues<Role>().Select(store.Pending).FirstOrDefault(s=>s!=null);
                if (pending != null)
                    Show("恢复上次连接", $"检测到未完成会话（{pending.Role} / {pending.Stage}）。已暂停新操作。",
                        ActionButton("查看恢复信息", () => MessageBoxW(IntPtr.Zero,
                            $"会话 {pending.Id}\n开始于 {pending.Started:g}\n请保留会话记录，保持物理断开，核对助手、共享、会话、规则和地址。仅由原管理端撤销并核实，勿删除记录。", "恢复信息", 0)),ActionButton("重新检查",Recover));
                else if (File.Exists(choice) && System.Text.Json.JsonSerializer.Deserialize<Role>(
                    File.ReadAllText(choice)) is var role && Enum.IsDefined(role)) Enter(role);
                else Choose();
            }
            Recover();
            Application.Create().UseWin32().UseDirect2D().Run(window);
        }
        catch (Exception e)
        {
            Environment.ExitCode = 1;
            MessageBoxW(IntPtr.Zero, e.HResult == unchecked((int)0x80070020)
                ? "Git Bridge 已在运行。" : "无法启动，请检查本机状态文件和目录权限。", "Git Bridge", 16);
        }
    }
}





