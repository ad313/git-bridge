function Import-Config {
    # update by deepseek 202611261406：读取同目录的 config.psd1。
    $path = Join-Path $script:ScriptDir 'config.psd1'
    if (-not (Test-Path -LiteralPath $path)) {
        throw "找不到配置文件：$path"
    }
    return Import-PowerShellDataFile -Path $path
}

function Normalize-Config {
    # update by deepseek 202611261406：补齐可选默认值，减少配置文件的必填项。
    param($Config)
    if (-not $Config.PrefixLength) { $Config.PrefixLength = 24 }
    if (-not $Config.ContainsKey('SmbShareName')) { $Config.SmbShareName = 'GitBridge' }
    if (-not $Config.ContainsKey('SmbUser')) { $Config.SmbUser = 'gitbridge' }
    if (-not $Config.ContainsKey('SmbEncrypt')) { $Config.SmbEncrypt = $true }
    if (-not $Config.HubRoot) { $Config.HubRoot = 'D:\git-hub' }
    if (-not $Config.ProtectedBranches) { $Config.ProtectedBranches = @('main', 'master', 'develop') }
    if (-not $Config.ContainsKey('AutoCloneLaptopRepos')) { $Config.AutoCloneLaptopRepos = $true }

    foreach ($repo in @($Config.Repos)) {
        if (-not $repo.ContainsKey('Hub') -or -not $repo.Hub) {
            $repo.Hub = Join-Path $Config.HubRoot "$($repo.Name).git"
        }
        if (-not $repo.ContainsKey('ServerPrefix')) {
            $repo.ServerPrefix = 'feature'
        }
        if (-not $repo.ContainsKey('ServerIncludeUser')) {
            $repo.ServerIncludeUser = $true
        }
        $repo.ServerPrefix = ([string]$repo.ServerPrefix).Trim('/')
    }
    return $Config
}

function Assert-Config {
    # update by deepseek 202611261406：在改网络之前校验关键参数，避免脚本跑到一半才报错。
    param($Config)
    if (-not $Config.SyncUser) { throw '配置缺少 SyncUser。' }
    if ($Config.SyncUser -notmatch '^[A-Za-z0-9._-]+$') {
        throw 'SyncUser 只能包含字母、数字、点、下划线、短横线。'
    }
    if (-not $Config.DirectIP -or -not $Config.DirectIP.Desktop -or -not $Config.DirectIP.Laptop) {
        throw '配置缺少 DirectIP.Desktop 或 DirectIP.Laptop。'
    }
    if ($Config.PrefixLength -ne 24) {
        throw '当前脚本仅支持 PrefixLength = 24 的直连网段。'
    }
    if (-not $Config.SmbShareName) { throw '配置缺少 SmbShareName。' }
    if (-not $Config.SmbUser) { throw '配置缺少 SmbUser。' }
    if (-not $Config.Adapter -or -not $Config.Adapter.Desktop -or -not $Config.Adapter.Laptop) {
        throw '配置缺少 Adapter.Desktop 或 Adapter.Laptop。'
    }
    if (-not $Config.HubRoot) { throw '配置缺少 HubRoot。' }
    if (-not $Config.Repos -or @($Config.Repos).Count -eq 0) {
        throw '配置里至少需要一个仓库（Repos）。'
    }

    # update by deepseek 202611261610：Hub 必须在 HubRoot 下，否则 SMB 共享根目录看不到它。
    $hubRootFull = [IO.Path]::GetFullPath([string]$Config.HubRoot).TrimEnd('\')
    foreach ($repo in @($Config.Repos)) {
        foreach ($field in @('Name', 'ServerUrl', 'DefaultBranch', 'Hub', 'LaptopWork')) {
            if (-not $repo[$field]) {
                throw "仓库配置缺少字段：$field"
            }
        }
        $hubFull = [IO.Path]::GetFullPath([string]$repo.Hub).TrimEnd('\')
        if (-not $hubFull.StartsWith($hubRootFull + '\', [StringComparison]::OrdinalIgnoreCase)) {
            throw "仓库 $($repo.Name) 的 Hub 必须在 HubRoot 下：Hub=$($repo.Hub)，HubRoot=$($Config.HubRoot)。如果改了 HubRoot，请同步修改 Hub，或删除 Hub 行使用默认路径。"
        }
        if ($repo.Name -notmatch '^[A-Za-z0-9._-]+$') {
            throw "仓库 Name 不合法：$($repo.Name)，只能字母、数字、点、下划线、短横线。"
        }
        if ($repo.DefaultBranch -notmatch '^[A-Za-z0-9._/-]+$') {
            throw "仓库 $($repo.Name) 的 DefaultBranch 不合法：$($repo.DefaultBranch)"
        }
        if ($repo.ServerPrefix -and $repo.ServerPrefix -notmatch '^[A-Za-z0-9._/-]+$') {
            throw "仓库 $($repo.Name) 的 ServerPrefix 不合法：$($repo.ServerPrefix)"
        }
        if ($repo.ServerIncludeUser -isnot [bool]) {
            throw "仓库 $($repo.Name) 的 ServerIncludeUser 必须是 `$true 或 `$false。"
        }
    }
}

