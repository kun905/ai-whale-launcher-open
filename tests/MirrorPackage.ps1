#requires -Version 7.4
# SPDX-License-Identifier: AGPL-3.0-only
# Offline tests using one previously signed stable release. Only alter test copies.
[CmdletBinding()]
param([string]$Tag='v0.4.5')
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetDirectoryName($PSScriptRoot)
$work=Join-Path $root ('artifacts/m8/prepare-'+[Guid]::NewGuid().ToString('N'))
$dist=Join-Path $work 'dist'
$mirror=Join-Path $work '测试 输出/release files'
& (Join-Path $root 'tools/PrepareUpdateMirror.ps1') -Tag $Tag -Output $dist
foreach($item in 'tools/PrepareUpdateMirror.ps1','resources/update-public.xml'){
    $target=Join-Path $work $item
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
    [IO.File]::Copy((Join-Path $root $item),$target)
}
$tool=Join-Path $work 'tools/PrepareUpdateMirror.ps1'
$release=Join-Path $dist $Tag
$original=Join-Path $root "dist/$Tag"
$base='AI-Whale-Launcher-'+$Tag.Substring(1)
$setup="$base-windows-x64-setup.exe"
$portable="$base-windows-x64-portable.zip"
$source="$base-source.zip"
$names=@($setup,$portable,$source,'manifest.json','manifest.sig','SHA256SUMS.txt')
function Assert-Rejected([string]$Message,[string]$Version=$Tag,[string]$Folder=(Join-Path $work 'rejected')){
    try{& $tool -Tag $Version -Output $Folder}
    catch{
        if(!$_.Exception.Message.StartsWith($Message,[StringComparison]::Ordinal)){throw}
        if($Folder -ne $mirror -and [IO.Path]::Exists($Folder)){throw 'Published invalid output.'}
        return
    }
    throw "Expected rejection: $Message"
}
& $tool -Tag $Tag -Output $mirror
Assert-Rejected 'Specify a new output directory' $Tag $mirror
Assert-Rejected 'A stable tag' "$Tag-beta.1"
Assert-Rejected 'A stable tag' "$Tag/../other"
if(@(Get-ChildItem -LiteralPath $mirror -Force).Count -ne 2 -or
   @(Get-ChildItem -LiteralPath (Join-Path $mirror $Tag) -Force).Count -ne 6){throw 'Unexpected mirror contents.'}
foreach($name in $names){
    $before=Get-FileHash -LiteralPath (Join-Path $original $name) -Algorithm SHA256
    $after=Get-FileHash -LiteralPath (Join-Path $mirror "$Tag/$name") -Algorithm SHA256
    if($before.Hash -ne $after.Hash){throw "Changed bytes: $name"}
}
$index=[IO.File]::ReadAllBytes((Join-Path $mirror 'latest.json'))
$expected=[ordered]@{
    manifest=[Convert]::ToBase64String([IO.File]::ReadAllBytes((Join-Path $original 'manifest.json')))
    signature=[Convert]::ToBase64String([IO.File]::ReadAllBytes((Join-Path $original 'manifest.sig')))
}|ConvertTo-Json -Compress
if($index.Length -gt 8192 -or ![Text.Encoding]::UTF8.GetString($index).Equals($expected)){throw 'Invalid latest.json.'}

foreach($name in $names){
    $file=Join-Path $release $name
    $bytes=[IO.File]::ReadAllBytes($file)
    $bytes[0]=$bytes[0] -bxor 1
    [IO.File]::WriteAllBytes($file,$bytes)
    try{
        if($name -in $setup,$portable){Assert-Rejected 'Signed tag or binary digest mismatch.'}
        elseif($name -like 'manifest.*'){Assert-Rejected 'Invalid update manifest signature.'}
        else{Assert-Rejected 'SHA256SUMS.txt does not match'}
    }finally{
        $bytes[0]=$bytes[0] -bxor 1
        [IO.File]::WriteAllBytes($file,$bytes)
    }
}

# Even a recomputed checksum must not make traversal in a source ZIP acceptable.
$file=Join-Path $release $source
$sums=Join-Path $release 'SHA256SUMS.txt'
$before=(Get-FileHash -LiteralPath $file).Hash.ToLowerInvariant()
$zip=[IO.Compression.ZipFile]::Open($file,[IO.Compression.ZipArchiveMode]::Update)
try{[void]$zip.CreateEntry('../escape.txt')}finally{$zip.Dispose()}
$after=(Get-FileHash -LiteralPath $file).Hash.ToLowerInvariant()
[IO.File]::WriteAllText($sums,[IO.File]::ReadAllText($sums).Replace($before,$after))
Assert-Rejected 'Unsafe or duplicate source archive path.'
[IO.File]::WriteAllText((Join-Path $release 'unexpected.exe'),'unexpected')
Assert-Rejected 'Expected only the six canonical stable release files.'
# Only remove this successful run's isolated fixture. Leave failures for inspection.
$fixture=Get-Item -LiteralPath $work
if($fixture.Parent.FullName -cne (Join-Path $root 'artifacts/m8') -or $fixture.FullName -cne $work -or
   $fixture.Name -cnotmatch '\Aprepare-[a-f0-9]{32}\z' -or ($fixture.Attributes -band [IO.FileAttributes]::ReparsePoint)){
    throw 'Refusing to clean an unexpected fixture path.'
}
Remove-Item -LiteralPath $fixture.FullName -Recurse -Force
"PASS $Tag mirror, $($index.Length)-byte index, six byte-identical assets and 11 rejection checks."
