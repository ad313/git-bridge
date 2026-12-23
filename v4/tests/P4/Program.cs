using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using BridgeDesktop;
using Bridge;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Reflection;
using static Bridge.Wire;
using Button=Aprillz.MewUI.Controls.Button;
using CheckBox=Aprillz.MewUI.Controls.CheckBox;
using Label=Aprillz.MewUI.Controls.Label;
using TextBox=Aprillz.MewUI.Controls.TextBox;
using Application=Aprillz.MewUI.Application;
using Window=Aprillz.MewUI.Window;

class Runner
{
    static readonly DirectoryInfo temp=Directory.CreateTempSubdirectory("BridgeP4-");
    static string P(string name)=>Path.Combine(temp.FullName,name);
    static string Git(string dir,params string[] args){
        var p=new ProcessStartInfo("git"){WorkingDirectory=dir,UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true,CreateNoWindow=true};
        foreach(var k in p.Environment.Keys.Where(x=>x.StartsWith("GIT_")).ToArray())p.Environment.Remove(k);
        p.Environment["GIT_CONFIG_NOSYSTEM"]="1";p.Environment["GIT_CONFIG_GLOBAL"]="NUL";
        foreach(var a in new[]{"-c","user.name=Preview Lab","-c","user.email=lab@example.invalid"}.Concat(args))p.ArgumentList.Add(a);
        using var proc=Process.Start(p)!;
        var text=proc.StandardOutput.ReadToEnd();var err=proc.StandardError.ReadToEnd();
        proc.WaitForExit();Check(proc.ExitCode==0,err);return text.Trim();
    }
    static string Commit(string dir,string name){
        File.WriteAllBytes(Path.Combine(dir,name),System.Security.Cryptography.RandomNumberGenerator.GetBytes(1024));
        Git(dir,"add","--",name);Git(dir,"commit","-qm",name);
        return Git(dir,"rev-parse","HEAD");
    }
    [DllImport("user32.dll")] static extern bool PrintWindow(nint h,nint dc,uint flags);
    [DllImport("user32.dll")] static extern bool GetClientRect(nint h,out System.Drawing.Rectangle rect);
    static void Shot(string name){
        var h=System.Diagnostics.Process.GetCurrentProcess().MainWindowHandle;
        Check(h!=0&&GetClientRect(h,out _));
        GetClientRect(h,out var r);
        using var bmp=new System.Drawing.Bitmap(r.Width,r.Height);
        using(var g=System.Drawing.Graphics.FromImage(bmp)){
            var dc=g.GetHdc();var ok=PrintWindow(h,dc,3);g.ReleaseHdc(dc);Check(ok);
        }
        if(output!=null) bmp.Save(Path.Combine(output,name+".png"),System.Drawing.Imaging.ImageFormat.Png);
        Console.WriteLine($"shot {name} {bmp.Width}x{bmp.Height}");
    }
    static string? output;
    static IEnumerable<Element> Walk(Element elem){
        yield return elem;
        if(elem is StackPanel row)foreach(var x in row.Children)foreach(var c in Walk(x)) yield return c;
        if(elem is Border box&&box.Child!=null)foreach(var c in Walk(box.Child))yield return c;
    }
    [STAThread]static void Main(string[] args){
        try{
            if(args.Length>0){output=Path.GetFullPath(args[0]);Check(!Directory.Exists(output));Directory.CreateDirectory(output);}
            using var s=new Session(P("profile"),true);
            var w=new Window().Title("GitBridge P4 sandbox").Resizable(940,760,780,560);
            var view=new Views(w,s);
            var names=new Dictionary<Button,string>();
            string title="";List<Element> els=[];
            view.Bound=(n,b)=>names[b]=n;
            view.Rendered=(n,rows)=>{title=n;els=rows.SelectMany(Walk).ToList();};
            view.PickFolder=_=>P("work");
            view.Home();
            var clicks=0;
            string Text()=>string.Join(" ",els.OfType<Label>().Select(x=>x.Text));
            void Click(string name){
                var b=els.OfType<Button>().FirstOrDefault(b=>names[b]==name)??throw new Exception(name+" missing in "+title+" "+Text());
                clicks++;
                typeof(Button).GetMethod("RaiseClick",BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)!.Invoke(b,null);
            }
            async Task UI(Action act){
                var tcs=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Application.Current!.Dispatcher!.BeginInvoke(()=>{try{act();tcs.SetResult();}catch(Exception e){tcs.SetException(e);}});
                await tcs.Task;
            }
            async Task Wait(string page){
                for(int i=0;i<1200;i++){
                    bool ok=false;
                    await UI(()=>{if(title=="操作未完成")throw new Exception(Text());ok=title==page;});
                    if(ok)return;
                    await Task.Delay(150);
                }
                throw new TimeoutException(title+" expected "+page);
            }
            async Task Tap(string label,string page){
                await UI(()=>Click(label));await Wait(page);
            }
            async Task Capture(string label){
                await Task.Delay(550);await UI(()=>Shot(label));
            }
            _=Task.Run(async ()=>{
                try{
                    await Task.Delay(1200);
                    await Capture("start");
                    var src=P("seed");var repo=P("lab.git");
                    Directory.CreateDirectory(src);Directory.CreateDirectory(P("work"));
                    Git(src,"init","-q","--template=","-b","dev");
                    var seed=Commit(src,"init.bin");Git(src,"branch","main");
                    Git(src,"clone","--bare","--no-local",src,repo);
                    await Tap("添加项目","添加模拟项目");
                    await UI(()=>{
                        var fields=els.OfType<TextBox>().ToArray();
                        fields[0].Text="示例工程";fields[1].Text=repo;fields[2].Text="dev,main";fields[3].Text="dev";
                    });
                    await Tap("确认绑定并更新快照","操作结果");
                    await Tap("返回概览","台式机概览");
                    var id=s.Config.Projects.Single().Id;
                    async Task<string> Publish(bool full,string? capture=null){
                        await Wait("导出试算");
                        if(capture!=null)await Capture(capture);
                        var entry=s.Service.ReadState().Events.Last(a=>a.Kind=="draft");
                        await UI(()=>{
                            Check(Text().Contains(entry.Bytes.ToString("N0")),"preview length");
                            if(full)els.OfType<CheckBox>().First().IsChecked=true;
                        });
                        await Tap("确认生成文件","已生成离线文件");
                        var path=s.Service.Published(entry.Pack!.Package);
                        Check(new FileInfo(path).Length==entry.Bytes);
                        await Tap("确认已转交一次","操作结果");
                        Console.WriteLine($"export {entry.Bytes} bytes, actions={clicks}");
                        return path;
                    }
                    async Task<string> Down(bool full,string? shot=null){
                        await UI(view.Home);
                        await Tap("导出离线包","选择下发范围");
                        await UI(()=>{foreach(var b in els.OfType<CheckBox>().Take(full?2:1))b.IsChecked=true;});
                        await Tap("试算离线包","导出试算");
                        return await Publish(full,shot);
                    }
                    async Task Receive(string file,bool desktop,bool missing=false){
                        await UI(view.Home);
                        if(desktop!=s.Desktop)await Tap(desktop?"切换到台式机":"切换到笔记本",desktop?"台式机概览":"笔记本概览");
                        await UI(()=>view.Open(file));await Wait("打开离线包");
                        await Tap("确认接收",missing?"需要补包":"操作结果");
                    }
                    async Task<string> Reply(){
                        await UI(view.Home);
                        await Tap("导出回执与补包请求","导出试算");
                        return await Publish(false);
                    }
                    await UI(view.Export);
                    await UI(()=>els.OfType<CheckBox>().First().IsChecked=true);
                    await Tap("试算离线包","导出试算");
                    await UI(()=>{Click("确认生成文件");Check(title=="操作未完成"&&Text().Contains("全量"));});
                    Check(s.Service.ReadState().Sent.Count==0);
                    await UI(view.Export);
                    await UI(()=>els.OfType<CheckBox>().First().IsChecked=true);
                    await Tap("试算离线包","导出试算");
                    await UI(()=>{
                        els.OfType<TextBox>().First().Text="1";els.OfType<CheckBox>().First().IsChecked=true;
                        Click("确认生成文件");Check(title=="操作未完成"&&Text().Contains("预算"));
                    });
                    Check(s.Service.ReadState().Sent.Count==0);
                    var first=await Down(true,"preview");
                    var invalid=s.Service.Inventory();
                    Check(invalid.Drafts.Length==2);
                    await UI(view.Storage);await Wait("流量与存储");
                    await Tap("确认清理上述试算文件","操作结果");
                    Check(s.Service.Inventory().Drafts.Length==0&&File.Exists(first));
                    Console.WriteLine("PASS confirmations and cleanup");
                    await Receive(first,false);
                    await Tap("返回概览","笔记本概览");
                    await Tap("首次获取  dev","确认首次获取");
                    await Tap("确认","操作结果");
                    Check(Git(P("work"),"rev-parse","HEAD")==seed);
                    var cache=s.Service.Cache(id);
                    Git(P("work"),"push","-q",cache,"dev");
                    Git(P("work"),"clone","--bare","--no-local",P("work"),P("old.git"));
                    await Receive(await Reply(),true);
                    await UI(view.Home);
                    await Tap("导出离线包","选择下发范围");
                    await UI(()=>{foreach(var box in els.OfType<CheckBox>())box.IsChecked=true;});
                    await Tap("试算离线包","操作结果");
                    await UI(()=>Check(Text().Contains("0 B")));
                    Console.WriteLine("PASS initial and unchanged");
                    string Next(string file){
                        var tip=Commit(src,file);Git(src,"push","-q",repo,"dev");return tip;
                    }
                    var read=Next("refresh.bin");
                    await UI(view.Home);
                    await Tap("更新快照","操作结果");
                    await Receive(await Down(false),false);
                    await UI(view.Home);
                    await Tap("检查更新与交接","工作区检查");await Capture("advance");
                    await Tap("确认快进","操作结果");
                    Check(Git(P("work"),"rev-parse","HEAD")==read);
                    Console.WriteLine("PASS read only");
                    var local=Commit(P("work"),"upload.bin");
                    await UI(view.Home);
                    await Tap("检查更新与交接","工作区检查");
                    await Tap("预览交接至 dev","交接预览");
                    await Tap("确认交接并试算","导出试算");
                    await Receive(await Publish(false),true);
                    await UI(view.Home);await Capture("home");
                    await Tap("复核推送","复核推送");
                    await Tap("核对提交范围","复核写入");
                    await Capture("review");
                    await Tap("确认写入模拟裸库","操作结果");
                    Check(Git(repo,"rev-parse","dev")==local);
                    await Receive(await Reply(),false);
                    Check(s.Service.ReadState().Results.Values.Any(a=>a.Kind=="pushed"));
                    await UI(view.Home);
                    await Tap("切换到台式机","台式机概览");
                    Console.WriteLine("PASS handoff");
                    Directory.Move(cache,P("retained.git"));Directory.Move(P("old.git"),cache);
                    Git(src,"pull","--ff-only",repo,"dev");
                    var final=Next("repair.bin");
                    await Tap("更新快照","操作结果");
                    await Receive(await Down(false),false,true);
                    await Capture("missing");
                    await Tap("生成补包请求","导出试算");
                    await Receive(await Publish(false),true);
                    var repair=await Down(false);
                    await Receive(repair,false);
                    Check(s.Service.ReadState().Tips[id.ToString("N")+"/dev"]==final);
                    Console.WriteLine("PASS repair");
                    await UI(view.Home);
                    await Tap("同步历史","同步历史");
                    await UI(()=>els.OfType<TextBox>().First().Text="upload.bin");
                    await Tap("搜索","同步历史");
                    await UI(()=>Check(els.OfType<Button>().Any(btn=>names[btn].Contains(local[..10])),"history query"));
                    await Capture("history");
                    await Tap("流量与存储","流量与存储");
                    await Capture("usage");
                    var sent=s.Service.ReadState().Events.Where(e=>e.Kind=="sent").Sum(e=>new FileInfo(s.Service.Published(e.Pack!.Package)).Length);
                    await UI(()=>Check(Text().Contains(sent.ToString("N0")),"meter"));
                    Console.WriteLine("PASS ledger "+sent);
                    await UI(view.Outbox);
                    await Tap("取回或登记转交","已生成离线文件");
                    await Tap("确认已转交一次","操作结果");
                    Check(s.Service.ReadState().Events.Count(e=>e.Kind=="resent")==1);
                    await UI(()=>view.History(true));await Wait("同步历史");
                    await UI(()=>Check(Text().Contains("缺前置")));
                    Check(view.Find(s.Service.ReadState().Events.ToArray(),"Preview Lab").Count>0);
                    Check(s.Service.CommitText(id,local,true).Contains("upload.bin"));
                    Console.WriteLine("PASS resend, errors, author and commit detail");
                    Console.WriteLine("PASS P4 clicks="+clicks);
                }catch(Exception e){Console.WriteLine(e);Environment.ExitCode=1;}
                finally{Application.Current!.Dispatcher!.BeginInvoke(()=>w.Close());}
            });
            Application.Create().UseWin32().UseDirect2D().Run(w);
        }finally{
            foreach(var f in temp.EnumerateFiles("*",SearchOption.AllDirectories))f.Attributes=FileAttributes.Normal;
            temp.Delete(true);Check(!Directory.Exists(temp.FullName));
        }
    }
}
