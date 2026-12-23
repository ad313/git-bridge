# update by deepseek 202611261406：新增 SMB 可用性检查脚本，支持台式机/笔记本两种角色。
#requires -Version 5.1
[CmdletBinding()]
param(
    [ValidateSet('Desktop', 'Laptop')]
    [string]$Role,
    [switch]$NoPause
)

$env:PSModulePath = "$PSHOME\Modules;$env:ProgramFiles\WindowsPowerShell\Modules"
$ErrorActionPreference = 'Stop'
$script:ScriptDir = $PSScriptRoot
$script:Failures = 0
$script:Warnings = 0

function Write-Step {
    param([string]$Text)
    Write-Host "`n=== $Text ===" -ForegroundColor Cyan
}

function Write-Info {
    param([string]$Text)
    Write-Host $Text -ForegroundColor Gray
}

function Write-Ok {
    param([string]$Text)
    Write-Host "[通过] $Text" -ForegroundColor Green
}

function Write-Warn {
    param([string]$Text)
    Write-Host "[注意] $Text" -ForegroundColor Yellow
    $script:Warnings++
}

function Write-Err {
    param([string]$Text)
    Write-Host "[失败] $Text" -ForegroundColor Red
    $script:Failures++
}

function Test-Admin {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Ensure-AdminForDesktop {
    # update by deepseek 202611261406：台式机检查共享/账号需要管理员权限。
    if ($Role -ne 'Desktop') { return }
    if (Test-Admin) { return }
    Write-Warn '台式机检查需要管理员权限，正在请求提升……'
    $argList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"", '-Role', 'Desktop')
    if ($NoPause) { $argList += '-NoPause' }
    try {
        Start-Process -FilePath 'powershell.exe' -Verb RunAs -ArgumentList $argList | Out-Null
    } catch {
        Write-Err "请求管理员权限失败：$($_.Exception.Message)"
        if (-not $NoPause) { Read-Host '按 Enter 退出' | Out-Null }
        exit 1
    }
    exit 0
}

function Import-Config {
    $path = Join-Path $script:ScriptDir 'config.psd1'
    if (-not (Test-Path -LiteralPath $path)) {
        throw "找不到配置文件：$path"
    }
    return Import-PowerShellDataFile -Path $path
}

function Get-GitExe {
    $cmd = Get-Command git.exe -ErrorAction SilentlyContinue
    if (-not $cmd) { $cmd = Get-Command git -ErrorAction SilentlyContinue }
    if (-not $cmd) { throw '未找到 git.exe。' }
    if ($cmd.Path) { return $cmd.Path }
    return $cmd.Source
}

function Get-FirewallState {
    try {
        $profiles = @(Get-NetFirewallProfile -ErrorAction Stop)
        if ($profiles.Count -eq 0) { return 'Unknown' }
        $enabled = @($profiles | Where-Object { [string]$_.Enabled -eq 'True' })
        if ($enabled.Count -eq 0) { return 'Disabled' }
        return 'Enabled'
    } catch {
        return 'Unknown'
    }
}

function Test-Desktop {
    param($Config)

    Write-Step '台式机 SMB 检查'
    Write-Info "共享名：$($Config.SmbShareName)"
    Write-Info "共享目录：$($Config.HubRoot)"
    Write-Info "SMB 账号：$($Config.SmbUser)"
    Write-Info "直连 IP：$($Config.DirectIP.Desktop)"

    # 1. SMB Server 服务
    $lanman = Get-Service -Name LanmanServer -ErrorAction SilentlyContinue
    if (-not $lanman) {
        Write-Err '找不到 LanmanServer 服务（Windows 文件共享服务）。'
    } elseif ($lanman.Status -eq 'Running') {
        Write-Ok "LanmanServer 服务正在运行。"
    } else {
        Write-Err "LanmanServer 服务状态是 $($lanman.Status)，SMB 不可用。请运行：Start-Service LanmanServer"
    }

    # 2. 445 监听
    $listen = @(Get-NetTCPConnection -State Listen -LocalPort 445 -ErrorAction SilentlyContinue)
    if ($listen.Count -gt 0) {
        Write-Ok 'TCP 445 正在监听。'
    } else {
        Write-Err 'TCP 445 没有监听，SMB 服务未启动或被禁用。'
    }

    # 3. 共享
    $share = Get-SmbShare -Name $Config.SmbShareName -ErrorAction SilentlyContinue
    if (-not $share) {
        Write-Warn "共享 $($Config.SmbShareName) 不存在。注意：共享只在台式机脚本“阶段 2/3”临时创建；如果还没进入直连阶段，这是正常的。"
    } elseif ([string]$share.Path -ne [string]$Config.HubRoot) {
        Write-Err "共享 $($Config.SmbShareName) 的路径是 $($share.Path)，配置里是 $($Config.HubRoot)。"
    } else {
        Write-Ok "共享存在且路径匹配：$($share.Path)"
    }

    # 4. 账号
    $user = Get-LocalUser -Name $Config.SmbUser -ErrorAction SilentlyContinue
    if (-not $user) {
        Write-Warn "本地账号 $($Config.SmbUser) 不存在。首次运行台式机脚本时会创建；如果还没初始化，这是正常的。"
    } elseif (-not $user.Enabled) {
        Write-Err "本地账号 $($Config.SmbUser) 已禁用。"
    } else {
        Write-Ok "本地账号 $($Config.SmbUser) 存在且已启用。"
    }

    # 5. 共享权限
    if ($share -and $user) {
        $access = @(Get-SmbShareAccess -Name $Config.SmbShareName -ErrorAction SilentlyContinue |
            Where-Object { $_.AccountName -like "*$($Config.SmbUser)" })
        if ($access.Count -gt 0) {
            Write-Ok "共享权限包含 $($Config.SmbUser)：$($access[0].AccessRight)"
        } else {
            Write-Warn "共享权限里没有找到 $($Config.SmbUser)，笔记本可能无法访问。"
        }
    }

    # 6. 防火墙状态
    $fw = Get-FirewallState
    if ($fw -eq 'Disabled') {
        Write-Ok 'Windows 防火墙已关闭，不需要 445 规则。'
    } elseif ($fw -eq 'Enabled') {
        $rule = Get-NetFirewallRule -DisplayName 'GitBridge-SMB' -ErrorAction SilentlyContinue
        if ($rule) {
            Write-Ok 'Windows 防火墙已启用，GitBridge-SMB 规则存在。'
        } else {
            Write-Warn 'Windows 防火墙已启用，但没有 GitBridge-SMB 规则；445 可能被拦截。请运行台式机脚本，或手工放行直连网段。'
        }
    } else {
        Write-Warn '无法读取防火墙状态；按“可能关闭”处理。'
    }

    # 7. 本机直连 IP / 端口
    $ip = Get-NetIPAddress -IPAddress $Config.DirectIP.Desktop -ErrorAction SilentlyContinue
    if ($ip) {
        Write-Ok "直连 IP 已配置：$($Config.DirectIP.Desktop)"
    } else {
        Write-Warn "本机当前没有 $($Config.DirectIP.Desktop)。如果还没进入直连阶段，这是正常的。"
    }
    if (Test-NetConnection -ComputerName $Config.DirectIP.Desktop -Port 445 -InformationLevel Quiet -WarningAction SilentlyContinue) {
        Write-Ok "本机 $($Config.DirectIP.Desktop):445 可连接。"
    } else {
        Write-Warn "本机 $($Config.DirectIP.Desktop):445 不可连接；如果当前不在直连阶段，这是正常的。"
    }

    # 8. hub 仓库
    if (Test-Path -LiteralPath $Config.HubRoot) {
        $repos = @(Get-ChildItem -LiteralPath $Config.HubRoot -Directory -Filter '*.git' -ErrorAction SilentlyContinue)
        if ($repos.Count -gt 0) {
            Write-Ok "hub 目录下发现 $($repos.Count) 个裸仓库。"
        } else {
            Write-Warn "hub 目录存在，但还没有 *.git 裸仓库；先运行台式机脚本阶段 1。"
        }
    } else {
        Write-Warn "hub 目录还不存在：$($Config.HubRoot)"
    }
}

function Test-UncAccessible {
    # update by deepseek 202611300850：未认证的 SMB 上 Test-Path 可能抛“拒绝访问”，统一吞掉。
    param([string]$Path)
    try {
        return [bool](Test-Path -LiteralPath $Path -ErrorAction Stop)
    } catch {
        return $false
    }
}

function Get-RepoShareRelativePath {
    # update by deepseek 202612101805：按 Hub 相对 HubRoot 的路径检查仓库，支持 GN560/xxx.git 这类子目录。
    param($Config, $Repo)
    $root = [IO.Path]::GetFullPath([string]$Config.HubRoot).TrimEnd('\')
    $hub = [IO.Path]::GetFullPath([string]$Repo.Hub).TrimEnd('\')
    if (-not $hub.StartsWith($root + '\', [StringComparison]::OrdinalIgnoreCase)) {
        return "$($Repo.Name).git"
    }
    return $hub.Substring($root.Length).TrimStart('\')
}

function Test-Laptop {
    param($Config)

    Write-Step '笔记本 SMB 检查'
    $desktop = $Config.DirectIP.Desktop
    $share = $Config.SmbShareName
    $unc = "\\$desktop\$share"
    Write-Info "目标：$unc"
    Write-Info "账号：$desktop\$($Config.SmbUser)"

    # 1. 445 连通性
    if (Test-NetConnection -ComputerName $desktop -Port 445 -InformationLevel Quiet -WarningAction SilentlyContinue) {
        Write-Ok "TCP $desktop`:445 可连接。"
    } else {
        Write-Err "TCP $desktop`:445 不可连接。请检查网线、直连 IP、台式机 SMB 服务。防火墙关闭并不代表 SMB 一定在监听。"
        return
    }

    # 2. 共享访问 / 认证
    if (-not (Test-UncAccessible -Path $unc)) {
        Write-Warn '共享当前不可访问，尝试用配置里的账号认证（会提示输入密码）。'
        $oldEap = $ErrorActionPreference
        $ErrorActionPreference = 'Continue'
        try {
            & net.exe use $unc /delete /y 2>$null | Out-Null
            & net.exe use $unc "/user:$desktop\$($Config.SmbUser)" *
            $netExit = $LASTEXITCODE
        } finally {
            $ErrorActionPreference = $oldEap
        }
        if ($netExit -ne 0) {
            Write-Err 'SMB 认证失败。请确认账号密码、共享名，以及台式机是否允许本地账号从网络登录。'
            return
        }
    }
    if (Test-UncAccessible -Path $unc) {
        Write-Ok "共享可访问：$unc"
    } else {
        Write-Err "认证后仍无法访问：$unc"
        return
    }

    # 3. 读目录
    try {
        $items = @(Get-ChildItem -LiteralPath $unc -ErrorAction Stop)
        Write-Ok "可以读取共享目录，当前有 $($items.Count) 个条目。"
    } catch {
        Write-Err "读取共享目录失败：$($_.Exception.Message)"
    }

    # 4. 写测试
    $probe = Join-Path $unc ".gitbridge-write-test-$PID"
    try {
        Set-Content -LiteralPath $probe -Value 'ok' -ErrorAction Stop
        Remove-Item -LiteralPath $probe -Force -ErrorAction Stop
        Write-Ok '共享目录可读可写。'
    } catch {
        Write-Err "共享目录写入失败：$($_.Exception.Message)"
        Remove-Item -LiteralPath $probe -Force -ErrorAction SilentlyContinue
    }

    # 5. Git 读取 hub 仓库
    try {
        $git = Get-GitExe
        $checked = 0
        foreach ($repo in @($Config.Repos)) {
            $relative = Get-RepoShareRelativePath -Config $Config -Repo $repo
            $repoPath = Join-Path $unc $relative
            if (-not (Test-UncAccessible -Path $repoPath)) {
                Write-Warn "hub 仓库还不存在：$repoPath"
                continue
            }
            $oldEap = $ErrorActionPreference
            $ErrorActionPreference = 'Continue'
            try {
                & $git ls-remote $repoPath 2>&1 | Out-Null
                $gitExit = $LASTEXITCODE
            } finally {
                $ErrorActionPreference = $oldEap
            }
            if ($gitExit -eq 0) {
                Write-Ok "Git 可读取：$($repo.Name)"
                $checked++
            } else {
                Write-Err "Git 读取失败：$($repo.Name)"
            }
        }
        if ($checked -eq 0) {
            Write-Warn '没有成功读取任何 hub 仓库；如果还没跑过台式机阶段 1，这是正常的。'
        }
    } catch {
        Write-Err "Git 检查失败：$($_.Exception.Message)"
    }
}

# ===== 主流程 =====
if (-not $Role) {
    $answer = Read-Host '请输入检查角色 Desktop 或 Laptop'
    if ($answer -notin @('Desktop', 'Laptop')) {
        Write-Err '角色只能是 Desktop 或 Laptop。'
        if (-not $NoPause) { Read-Host '按 Enter 退出' | Out-Null }
        exit 1
    }
    $Role = $answer
}

Ensure-AdminForDesktop

try {
    $cfg = Import-Config
} catch {
    Write-Err "配置读取失败：$($_.Exception.Message)"
    if (-not $NoPause) { Read-Host '按 Enter 退出' | Out-Null }
    exit 1
}

if (-not $cfg.DirectIP -or -not $cfg.DirectIP.Desktop -or -not $cfg.DirectIP.Laptop) {
    Write-Err '配置缺少 DirectIP.Desktop 或 DirectIP.Laptop。'
    if (-not $NoPause) { Read-Host '按 Enter 退出' | Out-Null }
    exit 1
}
if (-not $cfg.SmbShareName -or -not $cfg.SmbUser) {
    Write-Err '配置缺少 SmbShareName 或 SmbUser。'
    if (-not $NoPause) { Read-Host '按 Enter 退出' | Out-Null }
    exit 1
}

try {
    if ($Role -eq 'Desktop') {
        Test-Desktop -Config $cfg
    } else {
        Test-Laptop -Config $cfg
    }
} catch {
    Write-Err "检查过程出错：$($_.Exception.Message)"
}

Write-Host ''
if ($script:Failures -eq 0) {
    Write-Ok "SMB 检查完成：没有失败项，$($script:Warnings) 个注意项。"
} else {
    Write-Err "SMB 检查完成：$($script:Failures) 个失败项，$($script:Warnings) 个注意项。"
}

if (-not $NoPause) {
    Read-Host '按 Enter 退出' | Out-Null
}
if ($script:Failures -gt 0) { exit 1 }
exit 0
