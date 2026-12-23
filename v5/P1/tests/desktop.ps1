param([ValidateSet('preview','production')][string]$Mode='preview')
$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing
Add-Type @'
using System;
using System.Runtime.InteropServices;
public class GbWindow{
 public delegate bool Callback(IntPtr h,IntPtr l);
 [DllImport("user32.dll")] static extern bool EnumWindows(Callback c,IntPtr l);
 [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out uint pid);
 [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h,out Rect rect);
 [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h,IntPtr dc,int flags);
 [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h,uint msg,IntPtr w,IntPtr l);
 public struct Rect{public int x,y,r,b;}
 public static IntPtr Find(int id){
 IntPtr result=IntPtr.Zero;
 EnumWindows((h,l)=>{uint pid;Rect r;GetWindowThreadProcessId(h,out pid);GetWindowRect(h,out r);if(pid==id&&r.r-r.x>600)result=h;return true;},IntPtr.Zero);return result;}
 public static Rect Size(IntPtr h){Rect r;GetWindowRect(h,out r);return r;}
}
'@
$root=(Resolve-Path "$PSScriptRoot/..").Path
$profile=Join-Path ([IO.Path]::GetTempPath()) ('gb-vue-'+[guid]::NewGuid().ToString('N'))
$previous=$env:GB_P1_TEST_PROFILE
$env:GB_P1_TEST_PROFILE=$profile
function Test-Window([string]$suffix){
 $app=Start-Process -FilePath "$root/release/GitBridge-P1-$Mode.exe" -PassThru -WindowStyle Hidden
 $h=[intptr]::Zero
 try{
 for($i=0;$i -lt 60 -and !$h.ToInt64();$i++){Start-Sleep -Milliseconds 200;$h=[GbWindow]::Find($app.Id)}
 if(!$h.ToInt64()){throw 'no host'}
 $target=if($Mode -eq 'preview'){'交互预览'}else{'工作区'}
 $win=[Windows.Automation.AutomationElement]::FromHandle($h)
 for($i=0;$i -lt 60;$i++){
 Start-Sleep -Milliseconds 250
 $title=$win.Current.Name
 if($title.EndsWith($target)){break}
 }
 if(!$title.EndsWith($target)){throw "Vue + host readiness failed: $title"}
 if(Get-NetTCPConnection -OwningProcess $app.Id -State Listen -ErrorAction SilentlyContinue){throw 'Unexpected listener'}
 "PASS $title / embedded UI + binding / host has no TCP listener"
 }finally{
 if($h.ToInt64()){[void][GbWindow]::PostMessage($h,16,0,0)}
 if(!$app.WaitForExit(5000)){$app.Kill();throw 'close timeout'}
 }
}
try{Test-Window ''}finally{
 $env:GB_P1_TEST_PROFILE=$previous
 Start-Sleep -Seconds 7
 if((Test-Path $profile) -and (Resolve-Path $profile).Path -eq $profile -and (Split-Path $profile -Leaf) -match '^gb-vue-[a-f0-9]{32}$'){
 Remove-Item -LiteralPath $profile -Recurse -Force
 }
 if(Test-Path $profile){throw 'Profile cleanup failed'}
}

