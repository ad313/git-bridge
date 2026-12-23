using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using GitBridge;

// Scoped to the sandbox process. Does not use global keyboard or mouse input.
static class DeliveryUi
{
    delegate bool Visit(IntPtr handle,IntPtr value);
    [DllImport("user32.dll")] static extern bool EnumThreadWindows(int thread, Visit visit, IntPtr value);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr handle,StringBuilder text,int len);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h,int mode);
    [DllImport("user32.dll")] static extern int GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h,int id,int flags,int position);
    static string Title(IntPtr h)
    {
        var buf=new StringBuilder(256);
        GetWindowText(h,buf,256);
        return buf.ToString();
    }
    public static async Task Run(string root,Action<bool,string> check)
    {
        var key=Guid.NewGuid().ToString("N");
        var home=Path.Combine(Path.GetTempPath(),"Bridge-"+key);
        if (Path.Exists(home)) throw new IOException();
        var store=new Store(home);
        try
        {
            var git=new GitRunner(true);
            var source=Directory.CreateDirectory(Path.Combine(root,"target.git")).FullName;
            var peer=Directory.CreateDirectory(Path.Combine(root,"peer")).FullName;
            var work=Directory.CreateDirectory(Path.Combine(root,"work")).FullName;
            await git.Run(source,default,"init","--bare","-b","dev-test");
            await git.Run(peer,default,"init","-b","dev-test");
            await git.Run(peer,default,"commit","--allow-empty","-m","root");
            await git.Run(peer,default,"push",source,"dev-test");
            Directory.CreateDirectory(store.Home(Role.Server));
            var server=new ServerProjects(store);
            var id=Guid.NewGuid();
            server.Save(await server.Probe(source),new(id,source,"订单服务",0,true,"dev-test",[new("dev-test","dev-test",false)]));
            var sync=new Snapshots(store);
            var batch=await sync.Prepare();
            var client=new ClientProjects(store);
            client.Save(work,client.Discover(),[id]);
            await sync.Import(batch.Session);
            var repo=Path.Combine(work,"订单服务");
            File.WriteAllText(Path.Combine(repo,"user.txt"),"change");
            await git.Run(repo,default,"add","user.txt");
            await git.Run(repo,default,"commit","-m","离线开发");
            async Task Window(Role role,params (int Y,string Title)[] steps)
            {
                Store.Save(Path.Combine(home,"role.json"),role);
                using var p=Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"GitBridge.exe"),"--sandbox "+key)
                    {UseShellExecute=true,WindowStyle=ProcessWindowStyle.Hidden})!;
                IntPtr h=IntPtr.Zero;
                try
                {
                    for(int i=0;i<100 && h==IntPtr.Zero;i++)
                    {
                        await Task.Delay(150);
                        p.Refresh();
                        foreach(ProcessThread t in p.Threads)
                            EnumThreadWindows(t.Id,(w,_)=>{if(Title(w).StartsWith("Git Bridge 3")) h=w;return true;},IntPtr.Zero);
                    }
                    if(h==IntPtr.Zero) throw new Exception("sandbox window");
                    ShowWindow(h,4);
                    foreach (var step in steps)
                    {
                        await Task.Delay(650);
                        var scale=GetDpiForWindow(h)/96.0;
                        int pos=((int)(step.Y*scale)<<16)+(int)((step.Title=="同步历史"?75:step.Title=="存储管理"?185:135)*scale);
                        PostMessage(h,512,0,pos);
                        PostMessage(h,513,1,pos);
                        PostMessage(h,514,0,pos);
                        for(int i=0;i<200;i++)
                        {
                            await Task.Delay(300);
                            if(Title(h).Contains(step.Title) || i>=20 && Title(h).Contains("离线")) break;
                        }
                        check(Title(h).Contains(step.Title),Title(h)+" expected "+step.Title);
                    }
                }
                finally
                {
                    if(h!=IntPtr.Zero) PostMessage(h,16,0,0);
                    if(!p.WaitForExit(5000)) { p.Kill(); p.WaitForExit(); }
                }
            }
            await Window(Role.Client,(300,"同步历史"));
            await Window(Role.Client,(300,"存储管理"));
            await Window(Role.Client,(244,"交接本地提交"),(214,"核对交接"),(206,"交接结果"));
            await Window(Role.Server,(244,"收件与推送"),(130,"复核推送"),(267,"推送结果"));
            check(new Journal(store,Role.Server).Read().Any(a=>a.Direction=="推送" && a.Status.Contains("已推送并复核")) && new Journal(store,Role.Client).Read().Any(a=>a.Matches("离线开发","订单","dev-test","交接","已交接",null)),"offline timeline");
            check(await git.Run(repo,default,"rev-parse","HEAD")==await git.Run(source,default,"rev-parse","HEAD")
                && new Delivery(store).Book.Events.Sum(e=>e.Count)==1,"desktop round trip");
        }
        finally
        {
            if(Directory.Exists(home))
            {
                foreach(var f in Directory.EnumerateFiles(home,"*",SearchOption.AllDirectories)) File.SetAttributes(f,FileAttributes.Normal);
                Directory.Delete(home,true);
            }
            check(!Directory.Exists(home),"UI cleanup");
        }
    }
}
