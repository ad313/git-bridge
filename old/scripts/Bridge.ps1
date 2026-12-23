#requires -Version 5.1
param(
    [ValidateSet('Config','Backup','Direct','CloseShare','Restore')][string]$Action='Config',
    [ValidateSet('Desktop','Laptop')][string]$Role='Desktop',
    [ValidatePattern('^[a-f0-9]{32}$')][string]$Batch,
    [guid]$AdapterId=[guid]::Empty
)
$env:PSModulePath = "$PSHOME\Modules;$env:ProgramFiles\WindowsPowerShell\Modules"
$ErrorActionPreference='Stop'
if($Action -eq 'Config'){[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)}
$script:ScriptDir=Split-Path -Parent $PSScriptRoot
. "$PSScriptRoot\Config.ps1"
$state=Join-Path $ScriptDir 'state'
$file=Join-Path $state 'adapter.json'
$tag="GitBridge-$Batch"

function Get-IPv4Snapshot($nic) {
    $i=$nic.ifIndex
    $v=Get-NetIPInterface -InterfaceIndex $i -AddressFamily IPv4
    $ips=@(Get-NetIPAddress -InterfaceIndex $i -AddressFamily IPv4 -ErrorAction SilentlyContinue |
        Where-Object { $_.IPAddress -notlike '169.254.*' } | Select-Object IPAddress,PrefixLength,SkipAsSource,PrefixOrigin)
    $routes=@(Get-NetRoute -InterfaceIndex $i -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue |
        Select-Object NextHop,RouteMetric,Protocol)
    $key="HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\$(([guid]$nic.InterfaceGuid).ToString('B'))"
    $dns=[string](Get-ItemProperty -LiteralPath $key).NameServer
    $servers=@((Get-DnsClientServerAddress -InterfaceIndex $i -AddressFamily IPv4).ServerAddresses)
    [pscustomobject]@{
        Batch=$Batch; Role=$Role; Machine=$env:COMPUTERNAME; Guid=[string]$nic.InterfaceGuid
        Alias=$nic.Name; Disabled=($nic.Status -eq 'Disabled'); Dhcp=[string]$v.Dhcp
        Addresses=$ips; Routes=$routes; StaticDns=($dns.Trim().Length -gt 0); Dns=$servers
        Share=$cfg.SmbShareName; Path=(Join-Path $state "exchange-$Batch")
    }
}
function Close-Transfer($s) {
    if($s.Role -ne 'Desktop'){return}
    $share=Get-SmbShare | Where-Object Name -eq $s.Share
    if($share){
        if($share.Description -ne $tag -or $share.Path -ne $s.Path){throw '同名共享归属不符，保留原共享。'}
        Remove-SmbShare -Name $s.Share -Force
        if(Get-SmbShare | Where-Object Name -eq $s.Share){throw '共享仍然存在。'}
    }
    $rule=Get-NetFirewallRule -Name $tag -ErrorAction SilentlyContinue
    if($rule -and $rule.Description -eq $tag){Remove-NetFirewallRule -Name $tag}
    if(Get-NetFirewallRule -Name $tag -ErrorAction SilentlyContinue){throw '临时规则仍然存在。'}
}
function Clear-IPv4($i) {
    Set-NetIPInterface -InterfaceIndex $i -AddressFamily IPv4 -Dhcp Disabled
    Get-NetRoute -InterfaceIndex $i -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue |
        Remove-NetRoute -Confirm:$false
    Get-NetIPAddress -InterfaceIndex $i -AddressFamily IPv4 -ErrorAction SilentlyContinue |
        Where-Object IPAddress -NotLike '169.254.*' | Remove-NetIPAddress -Confirm:$false
}
function Restore-IPv4($s,$nic) {
    $i=$nic.ifIndex
    if($nic.Status -eq 'Disabled'){Enable-NetAdapter -Name $nic.Name -Confirm:$false; Start-Sleep -Seconds 2}
    Clear-IPv4 $i
    if($s.Dhcp -eq 'Enabled'){
        Set-NetIPInterface -InterfaceIndex $i -AddressFamily IPv4 -Dhcp Enabled
    }else{
        foreach($ip in $s.Addresses){
            New-NetIPAddress -InterfaceIndex $i -IPAddress $ip.IPAddress -PrefixLength $ip.PrefixLength -SkipAsSource $ip.SkipAsSource | Out-Null
        }
        foreach($r in $s.Routes){
            New-NetRoute -InterfaceIndex $i -DestinationPrefix '0.0.0.0/0' -NextHop $r.NextHop -RouteMetric $r.RouteMetric | Out-Null
        }
    }
    $dns=Get-DnsClientServerAddress -InterfaceIndex $i -AddressFamily IPv4
    if($s.StaticDns){$dns | Set-DnsClientServerAddress -ServerAddresses $s.Dns}
    else{$dns | Set-DnsClientServerAddress -ResetServerAddresses}
    $now=Get-IPv4Snapshot $nic
    if($now.Dhcp -ne $s.Dhcp -or $now.StaticDns -ne $s.StaticDns -or
        ($s.StaticDns -and ($now.Dns -join ',') -ne ($s.Dns -join ','))){throw 'DHCP 或 DNS 恢复检查失败。'}
    if($s.Dhcp -ne 'Enabled'){
        foreach($a in $s.Addresses){
            if(!($now.Addresses | Where-Object {$_.IPAddress -eq $a.IPAddress -and $_.PrefixLength -eq $a.PrefixLength})){throw '静态 IP 恢复检查失败。'}
        }
        foreach($r in $s.Routes){
            if(!($now.Routes | Where-Object {$_.NextHop -eq $r.NextHop -and $_.RouteMetric -eq $r.RouteMetric})){throw '网关恢复检查失败。'}
        }
    }
    if($s.Disabled){
        Disable-NetAdapter -Name $nic.Name -Confirm:$false
        if((Get-NetAdapter -Name $nic.Name).Status -ne 'Disabled'){throw '网卡未恢复禁用。'}
    }
}
try{
    if($Action -in 'Config','Backup','Direct'){
        $cfg=Normalize-Config (Import-Config)
        Assert-Config $cfg
        if($cfg.SmbShareName -notmatch '^[\w.-]+$' -or $cfg.SmbUser -notmatch '^[\w.-]+$'){throw '共享名称或账号无效。'}
        foreach($name in 'Desktop','Laptop'){
            $ip=[ipaddress]::Parse($cfg.DirectIP[$name])
            if($ip.AddressFamily -ne 'InterNetwork' -or $cfg.Adapter[$name] -match '[*?\[\]]'){throw 'IP 或网卡名称无效。'}
        }
        if($cfg.DirectIP.Desktop -eq $cfg.DirectIP.Laptop -or
           ($cfg.DirectIP.Desktop -replace '\.\d+$','') -ne ($cfg.DirectIP.Laptop -replace '\.\d+$','')){throw '两端应为同一子网的不同地址。'}
        $wired=@(Get-NetAdapter -Physical | Where-Object {
            $_.HardwareInterface -and ([string]$_.MediaType -eq '802.3' -or [int]$_.NdisPhysicalMedium -eq 14)
        })
        if($Action -eq 'Config'){
            $cfg['Wired']=@($wired | ForEach-Object {
                [pscustomobject]@{ Id=([guid]$_.InterfaceGuid).ToString('D'); Name=$_.Name; Description=$_.InterfaceDescription; Status=[string]$_.Status }
            })
            $cfg | ConvertTo-Json -Depth 8 -Compress
            exit 0
        }
        $selected=@($wired | Where-Object {
            if($AdapterId -ne [guid]::Empty){[guid]$_.InterfaceGuid -eq $AdapterId}
            else{$_.Name -eq $cfg.Adapter[$Role]}
        })
        if($selected.Count -ne 1 -or $selected[0].Name -match '[*?\[\]]'){throw '未找到指定物理有线网卡，请重新选择。'}
        $cfg.Adapter[$Role]=$selected[0].Name
    }
    if(!$Batch){throw '缺少会话编号。'}
    if($Action -eq 'Backup'){
        if(Test-Path -LiteralPath $file){throw '仍有未恢复的网卡备份。'}
        $nic=$selected[0]
        if($nic.Count -gt 1 -or !$nic.HardwareInterface){throw '需要唯一的物理网卡。'}
        if($Role -eq 'Desktop'){
            if(Get-SmbShare | Where-Object Name -eq $cfg.SmbShareName){throw '同名共享已存在，未修改。'}
            if(!(Get-LocalUser -Name $cfg.SmbUser).Enabled){throw '需要已启用的本机 SMB 专用账号。'}
            if((Get-Service LanmanServer).Status -ne 'Running'){throw '请先检查 Server 服务。'}
        }
        $snapshot=Get-IPv4Snapshot $nic
        if($snapshot.Dhcp -eq 'Enabled' -and (($snapshot.Addresses | Where-Object PrefixOrigin -eq 'Manual') -or
            ($snapshot.Routes | Where-Object Protocol -eq 'NetMgmt'))){throw '混合 DHCP 和手工路由暂不支持，未切换。'}
        if($snapshot.StaticDns -and !$snapshot.Dns){throw '无法读取手动 DNS。'}
        $snapshot | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath "$file.tmp" -Encoding UTF8
        if((Get-Content -LiteralPath "$file.tmp" -Raw | ConvertFrom-Json).Guid -ne $snapshot.Guid){throw '备份校验失败。'}
        Move-Item -LiteralPath "$file.tmp" -Destination $file
        exit 0
    }
    $saved=Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
    if($saved.Batch -ne $Batch -or $saved.Machine -ne $env:COMPUTERNAME -or $Role -ne $saved.Role -or
       $saved.Path -ne (Join-Path $state "exchange-$Batch")){throw '备份与本机或会话不匹配。'}
    if($Action -in 'CloseShare','Restore'){Close-Transfer $saved}
    if($Action -eq 'CloseShare'){exit 0}
    $nic=Get-NetAdapter | Where-Object InterfaceGuid -eq ([guid]$saved.Guid)
    if(!$nic -or $nic.Name -ne $saved.Alias){throw '原网卡已改变。'}
    if($Action -eq 'Restore'){
        Restore-IPv4 $saved $nic
        Remove-Item -LiteralPath $file
        exit 0
    }
    if([guid]$selected[0].InterfaceGuid -ne [guid]$saved.Guid -or $cfg.Adapter[$Role] -ne $nic.Name -or $cfg.SmbShareName -ne $saved.Share){throw '配置已改变。'}
    if($saved.Disabled){Enable-NetAdapter -Name $nic.Name -Confirm:$false;Start-Sleep -Seconds 2}
    $i=$nic.ifIndex
    Clear-IPv4 $i
    New-NetIPAddress -InterfaceIndex $i -IPAddress $cfg.DirectIP[$Role] -PrefixLength 24 | Out-Null
    Start-Sleep -Seconds 2
    if(!(Get-NetIPAddress -InterfaceIndex $i -IPAddress $cfg.DirectIP[$Role] | Where-Object AddressState -eq 'Preferred')){throw '请检查网线与 IP 冲突。'}
    if($Role -eq 'Desktop'){
        $account="$env:COMPUTERNAME\$($cfg.SmbUser)"
        $folder=$saved.Path
        $inbox=Join-Path $folder 'inbox'
        foreach($path in $folder,$inbox){
            if((Get-Item -LiteralPath $path).Attributes -band [IO.FileAttributes]::ReparsePoint){throw '拒绝共享链接目录。'}
        }
        # Scope access to the application owner, SYSTEM, administrators and the SMB account.
        $owner=([System.Security.Principal.NTAccount](Get-Acl -LiteralPath $folder).Owner).Translate([System.Security.Principal.SecurityIdentifier]).Value
        if((Get-LocalUser -Name $cfg.SmbUser).SID.Value -eq $owner){throw '共享账号必须与仓库所有者分开。'}
        & icacls.exe $folder /inheritance:r /grant:r "*$($owner):(OI)(CI)F" '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' "$($account):(OI)(CI)RX" | Out-Null
        if($LASTEXITCODE){throw '无法设置只读镜像权限。'}
        & icacls.exe $inbox /grant "$($account):(OI)(CI)M" | Out-Null
        if($LASTEXITCODE){throw '无法设置交接目录权限。'}
        New-NetFirewallRule -Name $tag -DisplayName $tag -Description $tag -Direction Inbound -Action Allow -Protocol TCP -LocalPort 445 -InterfaceAlias $nic.Name -LocalAddress $cfg.DirectIP.Desktop -RemoteAddress $cfg.DirectIP.Laptop | Out-Null
        New-SmbShare -Name $saved.Share -Path $folder -ChangeAccess $account -Description $tag -EncryptData ([bool]$cfg.SmbEncrypt) | Out-Null
    }
}catch{
    if($Action -eq 'Config'){[Console]::Error.WriteLine($_.Exception.Message)}
    elseif($Batch){[IO.File]::WriteAllText((Join-Path $state "$Batch.error"),$_.Exception.Message)}
    exit 1
}
