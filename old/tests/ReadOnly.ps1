#requires -Version 5.1
$ErrorActionPreference='Stop'
$env:PSModulePath="$PSHOME\Modules;$env:ProgramFiles\WindowsPowerShell\Modules"
$root=Split-Path -Parent $PSScriptRoot
$state=Join-Path $root 'state'
foreach($file in Get-ChildItem "$root\*.ps1","$root\scripts\*.ps1"){
    $errors=$null
    $tree=[System.Management.Automation.Language.Parser]::ParseFile($file.FullName,[ref]$null,[ref]$errors)
    if($errors){throw $errors[0]}
    if($file.Name -eq 'Bridge.ps1'){
        $fn=$tree.Find({param($node)$node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Get-IPv4Snapshot'},$true)
        . ([scriptblock]::Create($fn.Extent.Text))
    }
}
$cfg=Import-PowerShellDataFile "$root\config.psd1"
foreach($r in 'Desktop','Laptop'){
    $nic=Get-NetAdapter -Name $cfg.Adapter[$r] -ErrorAction SilentlyContinue
    if(!$nic){Write-Warning "$r adapter not present";continue}
    $s=Get-IPv4Snapshot $nic
    if(!$s.Guid -or !$s.Dhcp){throw 'Missing adapter snapshot fields'}
    "$r DHCP=$($s.Dhcp) Disabled=$($s.Disabled) Hardware=$($nic.HardwareInterface) AddressCount=$($s.Addresses.Count) StaticDNS=$($s.StaticDns)"
}
$archive=Join-Path $root 'archive\original-20261214'
$count=0
foreach($line in Get-Content -LiteralPath "$archive\SHA256.txt" -Encoding UTF8){
    $hash,$item=$line -split '  ',2
    if((Get-FileHash -LiteralPath "$archive\$item").Hash -ne $hash){throw "Archive mismatch $item"}
    $count++
}
if($count -ne 18){throw 'Incomplete archive'}
"Verified $count original files"
