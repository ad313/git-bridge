$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class P5Window {
    delegate bool Callback(IntPtr window, IntPtr state);
    [DllImport("user32.dll")] static extern bool EnumWindows(Callback callback, IntPtr state);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr window, uint message, IntPtr w, IntPtr l);
    public static IntPtr Find(int pid) {
        IntPtr result = IntPtr.Zero;
        EnumWindows((window, unused) => {
            int owner;
            GetWindowThreadProcessId(window, out owner);
            if (owner == pid && window != IntPtr.Zero) {
                result = window;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return result;
    }
}
'@
$program=(Resolve-Path "$PSScriptRoot/../release/GitBridge-P5.exe").Path
$tempBase=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
$lab=Join-Path $tempBase ('gitbridge-p5-native-'+[guid]::NewGuid().ToString('N'))
$previous=$env:LOCALAPPDATA
$env:LOCALAPPDATA=$lab
$apps=@()
function Wait-P5Window($process, [string]$suffix) {
    for ($i=0;$i -lt 90;$i++) {
        if ($process.HasExited) { throw "Desktop process exited before readiness" }
        $handle=[P5Window]::Find($process.Id)
        if ($handle -ne [IntPtr]::Zero) {
            $element=[Windows.Automation.AutomationElement]::FromHandle($handle)
            if ($element -and $element.Current.Name.EndsWith($suffix)) {
                if (Get-NetTCPConnection -OwningProcess $process.Id -State Listen -ErrorAction SilentlyContinue) { throw 'Unexpected TCP listener' }
                "PASS $($element.Current.Name) / no host TCP listener"
                return
            }
        }
        Start-Sleep -Milliseconds 250
    }
    throw "Desktop readiness timed out: $suffix"
}
try {
    $apps+=Start-Process -FilePath $program -ArgumentList '-profile','isolated' -PassThru -WindowStyle Hidden
    Wait-P5Window $apps[0] '设备设置'
    $apps+=Start-Process -FilePath $program -ArgumentList '-profile','isolated' -PassThru -WindowStyle Hidden
    Wait-P5Window $apps[1] '设备未就绪'
    $apps+=Start-Process -FilePath $program -ArgumentList '-profile','other' -PassThru -WindowStyle Hidden
    Wait-P5Window $apps[2] '设备设置'
} finally {
    foreach ($app in $apps) {
        if (!$app.HasExited) {
            $handle=[P5Window]::Find($app.Id)
            if ($handle -ne [IntPtr]::Zero) {
                [void][P5Window]::PostMessage($handle,16,[IntPtr]::Zero,[IntPtr]::Zero)
            }
            if (!$app.WaitForExit(8000)) { $app.Kill(); [void]$app.WaitForExit(4000) }
        }
    }
    $env:LOCALAPPDATA=$previous
    for ($i=0;$i -lt 12 -and (Test-Path -LiteralPath $lab);$i++) {
        $resolved=(Resolve-Path -LiteralPath $lab).Path
        if ($resolved -ne $lab -or (Split-Path $resolved -Parent) -ne $tempBase -or (Split-Path $resolved -Leaf) -notmatch '^gitbridge-p5-native-[a-f0-9]{32}$') { throw 'Unexpected cleanup path' }
        try { Remove-Item -LiteralPath $resolved -Recurse -Force -ErrorAction Stop }
        catch {
            if ($i -eq 11) { throw }
            Start-Sleep -Seconds 2
        }
    }
    if (Test-Path -LiteralPath $lab) { throw 'Temporary profile cleanup failed' }
}
'PASS primary and second-root profiles cleaned'


