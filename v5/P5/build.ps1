$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try {
  if (!(Test-Path node_modules)) {
    npm.cmd ci --no-audit --no-fund
    if ($LASTEXITCODE) { throw 'npm ci failed' }
  }
  npm.cmd run build
  if ($LASTEXITCODE) { throw 'frontend failed' }
  go build -trimpath -tags 'desktop,production,webview2loader' -ldflags '-s -w -H windowsgui' -o release/GitBridge-P5.exe .
  if ($LASTEXITCODE) { throw 'desktop build failed' }
} finally { Pop-Location }


