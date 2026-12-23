param([ValidateSet('preview','production')][string]$Mode='preview')
$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try{
 if(!(Test-Path node_modules)){npm.cmd ci --no-audit --no-fund;if($LASTEXITCODE){throw 'npm ci failed'}}
 $task=if($Mode -eq 'preview'){'previewbuild'}else{'build'}
 npm.cmd run $task
 if($LASTEXITCODE){throw 'frontend failed'}
 go build -trimpath -tags 'desktop,production,webview2loader' -ldflags '-s -w -H windowsgui' -o "release/GitBridge-P1-$Mode.exe" .
 if($LASTEXITCODE){throw 'host failed'}
}finally{Pop-Location}
