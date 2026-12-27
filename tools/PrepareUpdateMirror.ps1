#requires -Version 7.4
# SPDX-License-Identifier: AGPL-3.0-only
# Example: ./tools/PrepareUpdateMirror.ps1 -Tag v0.4.5 -Output 'artifacts/m8/release v0.4.5'
# Use only trusted local release output. The signed manifest covers the version
# and both binaries. SHA256SUMS.txt also checks local source archive integrity.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$Tag,
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$Output
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$utf8=[Text.UTF8Encoding]::new($false,$true)
$root=[IO.Path]::GetDirectoryName($PSScriptRoot)
if($Tag -cnotmatch '\Av(?:0|[1-9][0-9]{0,4})(?:\.(?:0|[1-9][0-9]{0,4})){2}\z'){
    throw 'A stable tag such as v0.4.5 is required.'
}
$version=$Tag.Substring(1)
$sourceDir=Join-Path $root "dist/$Tag"
$base="AI-Whale-Launcher-$version"
$setup="$base-windows-x64-setup.exe"
$portable="$base-windows-x64-portable.zip"
$source="$base-source.zip"
$assets=@($setup,$portable,$source,'manifest.json','manifest.sig')
$names=$assets+@('SHA256SUMS.txt')
if([string]::IsNullOrWhiteSpace($Output) -or $Output -match '^[\\/]{2}'){throw 'Specify a new local output directory.'}
$destination=[IO.Path]::TrimEndingDirectorySeparator($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output))
if(![IO.Path]::IsPathFullyQualified($destination) -or $destination -match '^[\\/]{2}' -or [IO.Path]::Exists($destination) -or
   $destination.StartsWith($sourceDir+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){
    throw 'Specify a new output directory outside the release folder.'
}

function Assert-MirrorDirectory([string]$Path){
    $item=Get-Item -LiteralPath $Path -Force
    if(!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)){
        throw "Expected an ordinary directory: $Path"
    }
}
function Read-MirrorFile([string]$Path,[int]$MaxBytes){
    $item=Get-Item -LiteralPath $Path -Force
    if($item.PSIsContainer -or $item.LinkType -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)){
        throw "Refusing linked or unexpected input: $($item.Name)"
    }
    $stream=[IO.File]::OpenRead($item.FullName)
    try{
        if($stream.Length -lt 1 -or $stream.Length -gt $MaxBytes){throw "Invalid file size: $($item.Name)"}
        $data=[byte[]]::new($stream.Length)
        $stream.ReadExactly($data,0,$data.Length)
        return ,$data
    }finally{$stream.Dispose()}
}
function Get-MirrorHash([byte[]]$Bytes){
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($Bytes)).ToLowerInvariant()
}
function Assert-MirrorSource([byte[]]$Bytes,[byte[]]$PublicKey){
    $zip=[IO.Compression.ZipArchive]::new([IO.MemoryStream]::new($Bytes,$false),[IO.Compression.ZipArchiveMode]::Read)
    try{
        $seen=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach($entry in $zip.Entries){
            $name=$entry.FullName
            if(!$seen.Add($name) -or $name -match '[\\:*?"<>|\x00-\x1f]|(?:^|/)(?:/|$)|[ .](?:/|$)' -or
                $name -match '(?:^|/)(?:con|nul|prn|aux|com[1-9]|lpt[1-9])(?:[./]|$)' -or
                ($entry.ExternalAttributes -band 0xf0000000) -eq 0xa0000000){
                throw 'Unsafe or duplicate source archive path.'
            }
        }
        foreach($name in 'LICENSE','README.md','build.ps1','src/Build.cs','resources/update-public.xml'){
            $entry=$zip.GetEntry($name)
            if(!$entry -or $entry.Length -lt 1 -or $entry.Length -gt 1MB){throw "Missing or invalid source entry: $name"}
            if($name -notin 'src/Build.cs','resources/update-public.xml'){continue}
            $data=[byte[]]::new($entry.Length)
            $reader=$entry.Open()
            try{$reader.ReadExactly($data,0,$data.Length)}finally{$reader.Dispose()}
            if($name -eq 'src/Build.cs'){
                $matchesInFile=[regex]::Matches($utf8.GetString($data),'(?m)^\s*internal const string Version\s*=\s*"([^"]+)";')
                if($matchesInFile.Count -ne 1 -or $matchesInFile[0].Groups[1].Value -cne $version){
                    throw 'Source version differs from the release tag.'
                }
            }elseif((Get-MirrorHash $data) -cne (Get-MirrorHash $PublicKey)){
                throw 'Source public key differs from the launcher key.'
            }
        }
    }finally{$zip.Dispose()}
}

foreach($dir in '.','resources','dist',"dist/$Tag"){Assert-MirrorDirectory (Join-Path $root $dir)}
$found=[string[]]@(Get-ChildItem -LiteralPath $sourceDir -Force -Name)
if($found.Count -ne $names.Count -or ![Collections.Generic.HashSet[string]]::new([string[]]$names).SetEquals($found)){
    throw 'Expected only the six canonical stable release files.'
}
$key=Read-MirrorFile (Join-Path $root 'resources/update-public.xml') 8192
$xml=$utf8.GetString($key)
if($xml -cnotmatch '\A\s*<RSAKeyValue>\s*<Modulus>[A-Za-z0-9+/=]+</Modulus>\s*<Exponent>[A-Za-z0-9+/=]+</Exponent>\s*</RSAKeyValue>\s*\z'){
    throw 'Expected only the public update key.'
}
# Only the exact bytes verified below are written. Do not re-open the input for copying.
$files=@{}
$hashes=@{}
foreach($name in $names){
    $limit=if($name -eq 'manifest.sig'){1024}elseif($name -in 'SHA256SUMS.txt','manifest.json'){4096}else{64MB}
    $files[$name]=Read-MirrorFile (Join-Path $sourceDir $name) $limit
    $hashes[$name]=Get-MirrorHash $files[$name]
}
$raw=$files['manifest.json']
$sig=$files['manifest.sig']
$rsa=[Security.Cryptography.RSA]::Create()
try{
    $rsa.FromXmlString($xml)
    if(!$rsa.VerifyData($raw,$sig,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)){
        throw 'Invalid update manifest signature.'
    }
}finally{$rsa.Dispose()}
$expected=[ordered]@{tag=$Tag;setup=$hashes[$setup];portable=$hashes[$portable]}|ConvertTo-Json -Compress
if(!$utf8.GetString($raw).Equals($expected)){throw 'Signed tag or binary digest mismatch.'}
$expectedSums=($assets|ForEach-Object {"$($hashes[$_])  $_"}) -join "`n"
$sums=$utf8.GetString($files['SHA256SUMS.txt']).Replace("`r`n","`n")
if(!$sums.Equals($expectedSums) -and !$sums.Equals($expectedSums+"`n")){throw 'SHA256SUMS.txt does not match the five assets.'}
Assert-MirrorSource $files[$source] $key
$index=[ordered]@{manifest=[Convert]::ToBase64String($raw);signature=[Convert]::ToBase64String($sig)}|ConvertTo-Json -Compress
$indexBytes=$utf8.GetBytes($index)
if($indexBytes.Length -gt 8192){throw 'Update index exceeds 8192 bytes.'}

# Rename the completed tree once on the same volume. Directory.Move refuses
# to replace a destination created by another process during preparation.
$parent=[IO.Path]::GetDirectoryName($destination)
for($dir=$parent;$dir;$dir=[IO.Path]::GetDirectoryName($dir)){
    if([IO.Path]::Exists($dir)){Assert-MirrorDirectory $dir}
}
[void][IO.Directory]::CreateDirectory($parent)
$stage=Join-Path $parent ('.whale-mirror-'+[Guid]::NewGuid().ToString('N'))
$versionDir=Join-Path $stage $Tag
[void](New-Item -ItemType Directory -Path $stage)
[void](New-Item -ItemType Directory -Path $versionDir)
$files['latest.json']=$indexBytes
$hashes['latest.json']=Get-MirrorHash $indexBytes
foreach($name in ($names+'latest.json')){
    $path=if($name -eq 'latest.json'){Join-Path $stage $name}else{Join-Path $versionDir $name}
    $stream=[IO.File]::Open($path,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try{$stream.Write($files[$name],0,$files[$name].Length)}finally{$stream.Dispose()}
    if((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $hashes[$name]){throw "Output verification failed: $name"}
}
if([IO.Path]::GetDirectoryName($stage) -cne $parent -or [IO.Path]::GetDirectoryName($destination) -cne $parent){
    throw 'Unexpected staging directory.'
}
[IO.Directory]::Move($stage,$destination)
"Prepared signed update mirror for $Tag at $destination"
