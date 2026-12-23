# PowerShell 7. Read only the fixed P0 evidence.
$ErrorActionPreference='Stop'
function Assert-Baseline($ok,$label){if(!$ok){throw $label}}
$dir=Join-Path $PSScriptRoot samples
$req=Get-Content "$PSScriptRoot/../01-详细需求.md" -Raw -Encoding utf8
$map=Get-Content "$PSScriptRoot/01-原型与需求.md" -Raw -Encoding utf8
$ids=[regex]::Matches($req,'\b[AWEISDH]\d{2}\b').Value | Sort-Object -Unique
$rows=[regex]::Matches($map,'(?m)^\| ([A-Z]\d\d) \| P\d \| T\d\d').ForEach({$_.Groups[1].Value})
Assert-Baseline ($ids.Count -eq 45 -and $rows.Count -eq 45 -and !(Compare-Object $ids $rows)) 'requirements'
Assert-Baseline ((Get-FileHash "$PSScriptRoot/../GitBridge.html").Hash -eq '247FE1D283F78213E4600CB0305BDF7DDC347D0792CD2CCB95346CE70BEBB342') 'prototype'
$shots=Get-ChildItem "$PSScriptRoot/output/playwright/*.png"
Assert-Baseline ($shots.Count -eq 10) 'screenshots'
foreach($shot in $shots){
 $bytes=[IO.File]::ReadAllBytes($shot.FullName)
 Assert-Baseline ([Convert]::ToHexString($bytes[16..23]) -eq '000005A000000384') $shot.Name
}
'PASS 45 IDs, prototype SHA256, 10 PNG 1440x900'
$log=Get-Content "$dir/run.txt" -Raw
$keys=@{}
$pair=$null
$packages=@{}
foreach($n in 1..7){
 $file=Get-Item "$dir/$n.*"
 $digest=(Get-FileHash $file.FullName).Hash
 Assert-Baseline ($log.Contains("$($file.Length) B $digest")) $file.Name
 if($n -le 3){
  $card=Get-Content $file.FullName -Raw | ConvertFrom-Json
  $data=[Convert]::FromBase64String($card.Data)
  $body=[Text.Encoding]::UTF8.GetString($data)|ConvertFrom-Json
  $key=[Security.Cryptography.RSA]::Create()
  $spki=[Convert]::FromBase64String($body.Key)
  $key.ImportSubjectPublicKeyInfo($spki,[ref]$null)
  Assert-Baseline ($key.VerifyData($data,[Convert]::FromBase64String($card.Signature),[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pss)) 'card'
  $fp=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($spki))
  Assert-Baseline ($log.Contains($fp)) 'fingerprint'
  if($n -eq 1){$pair=$body.Pair}
  Assert-Baseline ($body.Pair -eq $pair -and $body.Version -eq 'GBPair1') 'pair'
  if($n -eq 3){Assert-Baseline ($body.Projects.Count -eq 1) 'grant';$key.Dispose()}else{$keys[$body.Role]=$key}
 }else{
  $zip=[IO.Compression.ZipFile]::OpenRead($file.FullName)
  function Read-FixtureEntry($name){
   $stream=$zip.GetEntry($name).Open()
   $buf=[IO.MemoryStream]::new()
   try{$stream.CopyTo($buf);return ,$buf.ToArray()}finally{$stream.Dispose();$buf.Dispose()}
  }
  try{
   $data=Read-FixtureEntry 'manifest.json'
   $m=[Text.Encoding]::UTF8.GetString($data)|ConvertFrom-Json
   Assert-Baseline ($m.Pair -eq $pair -and $m.Schema -eq 1 -and $keys[$m.From].VerifyData($data,(Read-FixtureEntry 'manifest.sig'),[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)) 'manifest'
   foreach($i in $m.Items){
    $payload=Read-FixtureEntry ('data/'+$i.Id.Replace('-','')+'.bundle')
    Assert-Baseline ($payload.Length -eq $i.Size -and [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($payload)) -eq $i.Hash) 'bundle'
   }
   $packages[$n]=$m
  }finally{$zip.Dispose()}
 }
 "PASS $($file.Name) $($file.Length) B $digest"
}
foreach($key in $keys.Values){$key.Dispose()}
$a=$packages[4].Items[0]
$b=$packages[5].Items[0]
$c=$packages[7].Items[0]
Assert-Baseline ($a.Requires.Count -eq 0 -and $b.Heads[0].Base -eq $a.Heads[0].Tip -and $b.Heads[0].Expected -eq $a.Heads[0].Tip) 'return'
Assert-Baseline ($packages[6].Items.Count -eq 0 -and ($packages[6].Messages.Kind -join ',') -eq 'received,pushed') 'control'
foreach($msg in $packages[6].Messages){Assert-Baseline ($msg.Item -eq $b.Id -and $msg.Package -eq $packages[5].Package -and $msg.Oids[0] -eq $b.Heads[0].Tip) 'correlation'}
Assert-Baseline ($c.Requires[0] -eq $b.Heads[0].Tip -and $log.Contains('PASS '+$c.Heads[0].Tip)) 'delta'
'PASS receipt correlation and delta'
$lab=Join-Path ([IO.Path]::GetTempPath()) ('gb-check-'+[guid]::NewGuid().ToString('N'))
function Invoke-FixtureGit {
 $result=git -C $lab @args
 if($LASTEXITCODE){throw "Git failed $args"}
 $result
}
New-Item -ItemType Directory -Path $lab |Out-Null
try{
 Invoke-FixtureGit init -q --bare --object-format=sha1
 foreach($n in 4,5,7){
  $item=$packages[$n].Items[0]
  $zip=[IO.Compression.ZipFile]::OpenRead("$dir/$n.gbx")
  $file=Join-Path $lab "$n.bundle"
  try{[IO.File]::WriteAllBytes($file,(Read-FixtureEntry ('data/'+$item.Id.Replace('-','')+'.bundle')))}finally{$zip.Dispose()}
  Invoke-FixtureGit bundle unbundle $file
  $tip=$item.Heads[0].Tip
  Invoke-FixtureGit update-ref refs/heads/p5-sync $tip
  "V4 $n tree $(Invoke-FixtureGit rev-parse "$tip^{tree}")"
 }
 Invoke-FixtureGit bundle unbundle "$dir/full.bundle"
 Invoke-FixtureGit bundle verify "$dir/multi.bundle"
 $j=Get-Content "$dir/git.json" -Raw |ConvertFrom-Json
 foreach($k in 'A','B','C','D','E','F'){
  $oid=$j.ids.$k
  Assert-Baseline ((Invoke-FixtureGit rev-parse "$oid^{tree}") -eq $j.trees.$k) "tree $k"
  $changes=Invoke-FixtureGit diff-tree --root --no-commit-id -r --no-renames --name-status $oid
  Assert-Baseline (($changes -join '|') -ceq ($j.changes.$k -join '|')) "paths $k"
 }
 $events=$j.changes.B+$j.changes.C+$j.changes.D
 $net=Invoke-FixtureGit diff --no-renames --name-status $j.ids.A $j.ids.D
 Assert-Baseline ((Invoke-FixtureGit rev-list --count "$($j.ids.A)..$($j.ids.D)") -eq 3 -and $events.Count -eq 12 -and ($events | ForEach-Object {$_.Substring(2)} | Sort-Object -Unique).Count -eq 6 -and $net.Count -eq 4 -and ($net -join '|') -ceq ($j.net -join '|')) 'T15'
 'PASS T15 Git 3/12/6/4'
}finally{
 if((Split-Path $lab -Leaf) -match '^gb-check-[0-9a-f]{32}$' -and (Split-Path $lab) -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath())){
  Remove-Item -LiteralPath $lab -Recurse -Force
 }
 Assert-Baseline (!(Test-Path $lab)) 'cleanup'
}

