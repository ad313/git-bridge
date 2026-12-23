#requires -Version 7.4
$ErrorActionPreference='Stop'
$root=[IO.Directory]::CreateTempSubdirectory('gb4-').FullName
$keys=@{D=[Security.Cryptography.RSA]::Create(2048);L=[Security.Cryptography.RSA]::Create(2048)}
$pair=[guid]::NewGuid();$project=[guid]::NewGuid()
$pad=[Security.Cryptography.RSASignaturePadding]::Pkcs1
$hash=[Security.Cryptography.HashAlgorithmName]::SHA256
function Invoke-LocalGit($repo){
  $result=& git -C "$root/$repo" -c core.autocrlf=false -c user.name=Test -c user.email=test@example.invalid -c commit.gpgSign=false -c gc.auto=0 -c pack.compression=6 @args
  if($LASTEXITCODE){throw "Git $repo $args"}
  $result
}
function Add-Change($repo,$name,$size){
  $bytes=[byte[]]::new($size)
  [Random]::new($size+$name.Length).NextBytes($bytes)
  if($size -eq 1024){for($i=0;$i -lt $size;$i++){$bytes[$i]=65+($bytes[$i]%26)}}
  [IO.File]::WriteAllBytes("$root/$repo/$name",$bytes)
  Invoke-LocalGit $repo add -- $name
  Invoke-LocalGit $repo commit -qm $name
  Invoke-LocalGit $repo rev-parse HEAD
}
function New-Sample($name,$from,$base,$kind,$multi=$false){
  $timer=[Diagnostics.Stopwatch]::StartNew()
  $to=if($from -eq 'D'){'L'}else{'D'}
  $key=$keys[$from];$id=[guid]::NewGuid()
  $tip=Invoke-LocalGit $from rev-parse HEAD
  $m=@{schema=1;packageId=[guid]::NewGuid();pairId=$pair;from=$from;to=$to;generation=1;sequence=$report.Count+1;created=[datetime]::UtcNow;items=@();messages=@()}
  $payload=$null
  if($kind -ne 'data'){
    $m.messages+=@{type=$kind;projectId=$project;packageId=[guid]::NewGuid();itemId=[guid]::NewGuid();taskId=[guid]::NewGuid();version=1;oid=$tip}
  }
  if($kind -in 'data','received'){
    $path="$root/$name.bundle"
    $refs=@('refs/heads/main')
    if($multi){$refs+='refs/heads/shared'}
    if($base){$refs+="^$base"}
    Invoke-LocalGit $from bundle create $path @refs
    $payload=[IO.File]::ReadAllBytes($path)
    $m.items+=@{itemId=$id;projectId=$project;revision=1;format='sha1';source='main';target='main';tip=$tip;heads=@(Invoke-LocalGit $from bundle list-heads $path);base=$base;expected=$base;length=$payload.Length;sha256=(Get-FileHash $path).Hash}
  }
  $json=[Text.Encoding]::UTF8.GetBytes(($m|ConvertTo-Json -Depth 8 -Compress))
  $files=@{'manifest.json'=$json;'manifest.sig'=$key.SignData($json,$hash,$pad)}
  if($payload){$files["data/$id.bundle"]=$payload}
  $file="$root/$name.gbx"
  $zip=[IO.Compression.ZipFile]::Open($file,'Create')
  try{foreach($f in $files.Keys){
    $level=if($f -eq 'manifest.json'){'Optimal'}else{'NoCompression'}
    $s=$zip.CreateEntry($f,[IO.Compression.CompressionLevel]$level).Open()
    try{$s.Write($files[$f])}finally{$s.Dispose()}
  }}finally{$zip.Dispose()}
  $timer.Stop()
  $dir=New-Item -ItemType Directory "$root/$name-in"
  [IO.Compression.ZipFile]::ExtractToDirectory($file,$dir.FullName)
  if(!$key.VerifyData([IO.File]::ReadAllBytes("$dir/manifest.json"),[IO.File]::ReadAllBytes("$dir/manifest.sig"),$hash,$pad)){throw 'signature'}
  if($payload -and (Get-FileHash "$dir/data/$id.bundle").Hash -ne $m.items[0].sha256){throw 'digest'}
  $report[$name]=[ordered]@{bytes=(Get-Item $file).Length;bundle=$payload.Length;ms=$timer.ElapsedMilliseconds}
  if($payload){return "$dir/data/$id.bundle"}
}
function Receive-Sample($repo,$file,$target){
  Invoke-LocalGit $repo bundle verify $file 2>$null | Out-Null
  Invoke-LocalGit $repo fetch -q $file refs/heads/main
  Invoke-LocalGit $repo merge -q --ff-only FETCH_HEAD
  if((Invoke-LocalGit $repo rev-parse HEAD) -ne $target){throw 'tip'}
  Invoke-LocalGit $repo fsck --full --no-progress | Out-Null
}
$report=[ordered]@{}
try{
  foreach($repo in 'D','L','R'){
    New-Item -ItemType Directory "$root/$repo" | Out-Null
    Invoke-LocalGit $repo init -q -b main --template=
  }
  $a=Add-Change D seed.bin 33554432
  Invoke-LocalGit D branch shared
  $initial=New-Sample initial D $null data $true
  Receive-Sample L $initial $a
  Receive-Sample R $initial $a
  New-Sample request L $null request
  $b=Add-Change D down.txt 1024
  $down=New-Sample down D $a data
  New-Sample downFull D $null data | Out-Null
  Receive-Sample L $down $b
  $c=Add-Change L up.txt 1024
  $up=New-Sample up L $b received
  New-Sample upFull L $null received | Out-Null
  Receive-Sample D $up $c
  New-Sample result D $null included
  & git -C "$root/R" bundle verify $up *> $null
  if(!$LASTEXITCODE){throw 'missing prerequisite accepted'}
  New-Sample repairRequest L $null missing
  $repair=New-Sample repair D $a data
  Receive-Sample R $repair $c
  $total=$report.request.bytes+$report.down.bytes+$report.up.bytes+$report.result.bytes
  if($total -ge 524288 -or $report.result.bytes -gt 16384 -or $report.down.bytes*100 -ge $report.downFull.bytes -or $report.up.bytes*100 -ge $report.upFull.bytes){throw 'budget'}
  $report|ConvertTo-Json
  "roundtrip=$total"
}finally{
  foreach($k in $keys.Values){$k.Dispose()}
  if((Split-Path $root -Parent) -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and (Split-Path $root -Leaf) -like 'gb4-*'){
    Remove-Item -LiteralPath $root -Recurse -Force
  }
  if(Test-Path $root){throw "Cleanup failed $root"}
}
