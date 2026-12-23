#requires -Version 5.1
[CmdletBinding()]
param([switch]$Offline)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$temp=Join-Path $root ('.publish-'+[guid]::NewGuid().ToString('N'))
$pkg=Join-Path $temp 'package'
$runtime='10.0.15'
$cache=if($env:NUGET_PACKAGES){$env:NUGET_PACKAGES}else{Join-Path $HOME '.nuget\packages'}
if(Test-Path -LiteralPath "$root\.bridge.lock"){
    $lock=[IO.File]::Open("$root\.bridge.lock",'Open','ReadWrite','None')
    $lock.Dispose()
}
if(Test-Path -LiteralPath "$root\state\desktop-session.json"){throw 'Finish the existing session before publishing.'}
New-Item -Type Directory -Path $pkg,"$pkg\scripts","$pkg\licenses"|Out-Null
try {
    $source=@()
    if($Offline){$source+=("-p:RestoreSources="+$cache)}
    dotnet publish "$root\src\GitBridge.csproj" -c Release -r win-x64 -p:PublishAot=true "-p:RuntimeFrameworkVersion=$runtime" @source -o "$temp\out"
    if($LASTEXITCODE){throw 'Publish failed'}
    Copy-Item -LiteralPath "$temp\out\GitBridge.exe","$root\config.psd1" -Destination $pkg
    Copy-Item -LiteralPath "$PSScriptRoot\Bridge.ps1","$PSScriptRoot\Config.ps1" -Destination "$pkg\scripts"
    Copy-Item -LiteralPath (Get-ChildItem "$root\docs\03-*.md").FullName -Destination "$pkg\README.md"
    Copy-Item -LiteralPath "$cache\microsoft.netcore.app.runtime.win-x64\$runtime\LICENSE.TXT","$cache\microsoft.netcore.app.runtime.win-x64\$runtime\THIRD-PARTY-NOTICES.TXT","$cache\aprillz.mewui.windows\0.22.1\THIRD_PARTY_NOTICES.md","$PSScriptRoot\MewUI-LICENSE.txt" -Destination "$pkg\licenses"
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($pkg,"$temp\GitBridge-win-x64.zip")
    Copy-Item -LiteralPath "$pkg\GitBridge.exe","$temp\GitBridge-win-x64.zip" -Destination $root -Force
    Get-FileHash -LiteralPath "$root\GitBridge.exe","$root\GitBridge-win-x64.zip"
} finally {
    if((Split-Path -Parent $temp) -eq $root -and (Split-Path -Leaf $temp) -match '^\.publish-[a-f0-9]{32}$'){
        Remove-Item -LiteralPath $temp -Recurse -Force
    }
}
