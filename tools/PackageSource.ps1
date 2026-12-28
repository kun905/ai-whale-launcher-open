#requires -Version 7.4
# Run after build.ps1 -Candidate -Sign or -LocalBeta -Sign. The signature covers the
# original two binaries only. The source archive has a separate local digest.
[CmdletBinding()]
param([switch]$BetaOnly)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetDirectoryName($PSScriptRoot)
$utf8=[Text.UTF8Encoding]::new($false,$true)

function Assert-WhalePackagePath([string]$Path,[bool]$Directory=$false) {
    $item=Get-Item -LiteralPath $Path -Force
    if($item.PSIsContainer -ne $Directory -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
       $item.LinkType -eq 'HardLink'){throw "Unexpected file type or linked path: $($item.Name)"}
}
function Get-WhaleSha256($Data) {
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($Data)).ToLowerInvariant()
}

# Include untracked project sources. Never walk the repo root, build output,
# hidden directories or links. Only known data/metadata filenames are eligible.
function Get-WhaleSourceNames([string]$Folder) {
    foreach($item in Get-ChildItem -LiteralPath (Join-Path $root $Folder) -Force){
        $name=$item.Name
        $relative="$Folder/$name"
        if($item.PSIsContainer){
            if($name -match '^\.|^(?:target|build|dist|artifacts|node_modules|__pycache__|bin|obj|cache|tmp|logs?|secrets?|credentials?|backups?)$'){continue}
            if($Folder -eq 'native' -and $name -notin 'src','tests'){continue}
            Assert-WhalePackagePath $item.FullName $true
            Get-WhaleSourceNames $relative
            continue
        }
        if($name.StartsWith('.') -and $relative -cne 'native/.gitignore'){continue}
        if($name -match '(^|[._-])(private|secrets?|password|credentials?|bak|old|tmp)([._-]|$)|\.(local|backup)\.'){continue}
        if($relative -cmatch '^(src/.+\.cs|tests/.+\.(cs|ps1|go|py|js|cjs|md)|tools/.+\.ps1|ui/.+\.(html|css|js))$' -or
           $relative -cmatch '^native/(\.gitignore|Cargo\.toml|Cargo\.lock|README\.md|THIRD_PARTY_NOTICES\.txt|(src|tests)/.+\.rs)$' -or
           $relative -cmatch '^(docs/(.+\.(png|md)|M7\.0/tools\.json)|licenses/[^/]+\.txt|packaging/([^/]+\.(nsi|cmd)|使用说明\.txt|download\.html))$' -or
           $relative -cmatch '^resources/(app\.manifest|offline-zh\.js|image-tools\.json|update-public\.xml|whale\.(ico|jpg))$'){
            $relative
        }
    }
}

foreach($dir in '.','src','resources','dist'){Assert-WhalePackagePath (Join-Path $root $dir) $true}
$build=Join-Path $root 'src/Build.cs'
$public=Join-Path $root 'resources/update-public.xml'
Assert-WhalePackagePath $build
Assert-WhalePackagePath $public
$buildBytes=[IO.File]::ReadAllBytes($build)
$versions=[regex]::Matches($utf8.GetString($buildBytes),'(?m)^\s*internal const string Version\s*=\s*"(\d+\.\d+\.\d+(?:-beta\.\d+)?)";')
if($versions.Count -ne 1){throw 'Expected one release version in src/Build.cs.'}
$version=$versions[0].Groups[1].Value
if($BetaOnly -and !$version.Contains('-beta.')){throw 'Expected a beta version. Use PackageSource.ps1 for a stable candidate.'}
$outDir=Join-Path $root "dist/v$version"
Assert-WhalePackagePath $outDir $true
$base="AI-Whale-Launcher-$version"
$setup="$base-windows-x64-setup.exe"
$portable="$base-windows-x64-portable.zip"
$source="$base-source.zip"
$sums='SHA256SUMS.txt'
$sources=@('.gitattributes','.gitignore','LICENSE','NOTICE.md','README.md','build.ps1')
foreach($dir in 'docs','licenses','native','packaging','resources','src','tests','tools','ui'){
    Assert-WhalePackagePath (Join-Path $root $dir) $true
    $sources+=@(Get-WhaleSourceNames $dir)
}
foreach($required in 'src/Build.cs','native/Cargo.lock','native/Cargo.toml','native/src/main.rs','native/src/image_mcp/main.rs',
                     'src/LocaleChild.cs','src/OfflineChinese.cs','resources/offline-zh.js','tests/OfflineChinese.cjs',
                     'tests/OfflineChineseTests.cs','tests/OfflinePreferenceTests.cs',
                     'src/CodexUpdates.cs','tests/CodexUpdateTests.cs','tests/ui.cjs',
                     'src/VideoApi.cs','src/VideoJobs.cs','src/VideoMcp.cs','src/VideoDownload.cs',
                     'src/VideoGrant.cs','src/VideoConsent.cs','src/VideoRegistration.cs','src/VideoActions.cs',
                     'tests/VideoTests.cs','tests/video/OfflineWorker.cs','tests/video/codex_interop.py',
                     'tests/video/go_transport.py','tests/video/transport_test.go','docs/v0.7.0-beta.1-video.md',
                     'native/src/backup.rs','native/src/image_mcp/local_host.rs',
                     'tests/Suite.cs','resources/update-public.xml','tools/Sign.ps1','tools/PackageSource.ps1','packaging/installer.nsi'){
    if($sources -cnotcontains $required){throw "Missing required source: $required"}
}
[string[]]$names=$sources
[Array]::Sort($names,[StringComparer]::Ordinal)
$staged=Join-Path $outDir ('.source-'+[Guid]::NewGuid().ToString('N'))
$handles=@{}
try {
    # Keep signed inputs open read-only through publication. Never use the
    # stable manifest or trust checksums saved by a previous build.
    $handles.lock=[IO.FileStream]::new((Join-Path $outDir '.source-package.lock'),[IO.FileMode]::CreateNew,
        [IO.FileAccess]::ReadWrite,[IO.FileShare]::None,1,[IO.FileOptions]::DeleteOnClose)
    foreach($name in 'manifest.json','manifest.sig',$setup,$portable){
        $file=Join-Path $outDir $name
        Assert-WhalePackagePath $file
        $handles[$name]=[IO.File]::OpenRead($file)
        $size=$handles[$name].Length
        if($size -lt 1 -or $size -gt 64MB -or ($name -like 'manifest.*' -and $size -gt 4096)){throw "Invalid file size: $name"}
    }
    $manifest=[IO.File]::ReadAllBytes((Join-Path $outDir 'manifest.json'))
    $signature=[IO.File]::ReadAllBytes((Join-Path $outDir 'manifest.sig'))
    $keyBytes=[IO.File]::ReadAllBytes($public)
    $rsa=[Security.Cryptography.RSA]::Create()
    try {
        $xml=$utf8.GetString($keyBytes)
        if($xml -notmatch '^\s*<RSAKeyValue>\s*<Modulus>[\w+/=]+</Modulus>\s*<Exponent>[\w+/=]+</Exponent>\s*</RSAKeyValue>\s*$'){
            throw 'Expected the public update key only.'
        }
        $rsa.FromXmlString($xml)
        if(!$rsa.VerifyData($manifest,$signature,[Security.Cryptography.HashAlgorithmName]::SHA256,
            [Security.Cryptography.RSASignaturePadding]::Pkcs1)){throw 'Invalid update manifest signature.'}
    } finally {$rsa.Dispose()}
    $h1=Get-WhaleSha256 ($handles[$setup])
    $h2=Get-WhaleSha256 ($handles[$portable])
    $expected=[ordered]@{tag="v$version";setup=$h1;portable=$h2}|ConvertTo-Json -Compress
    if($utf8.GetString($manifest) -cne $expected){throw 'Signed tag or binary digest does not match this build.'}

    $paths=@([IO.Path]::GetDirectoryName($root),[Environment]::GetFolderPath('UserProfile'))
    $hashes=[Collections.Generic.Dictionary[string,string]]::new([StringComparer]::OrdinalIgnoreCase)
    $zip=[IO.Compression.ZipFile]::Open("$staged.zip",[IO.Compression.ZipArchiveMode]::Create,$utf8)
    try {
        foreach($name in $names){
            $path=Join-Path $root $name
            Assert-WhalePackagePath $path
            $data=[IO.File]::ReadAllBytes($path)
            if($name -notmatch '\.(ico|jpg|png)$'){
                # Some third-party notices may not use UTF-8. Preserve bytes.
                $text=[Text.Encoding]::UTF8.GetString($data)
                if($text -match '-----BEGIN [A-Z ]*PRIVATE KEY-----|(?:awdev_|awi1_)[a-f0-9]{64}|sk-[A-Za-z0-9_-]{28,}|gh[pousr]_[A-Za-z0-9]{36,}'){
                    throw "Possible secret in source: $name"
                }
                $normalized=$text.Replace('\\','/').Replace('\','/')
                foreach($local in $paths){
                    if($local.Length -gt 3 -and $normalized.Contains($local.Replace('\','/'),[StringComparison]::OrdinalIgnoreCase)){
                        throw "Local machine path in source: $name"
                    }
                }
            }
            $hashes.Add($name,(Get-WhaleSha256 $data))
            $entry=$zip.CreateEntry($name,[IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime=[DateTimeOffset]::new(2000,1,1,0,0,0,[TimeSpan]::Zero)
            $stream=$entry.Open()
            try {$stream.Write($data,0,$data.Length)} finally {$stream.Dispose()}
        }
    } finally {$zip.Dispose()}
    if($hashes['src/Build.cs'] -cne (Get-WhaleSha256 $buildBytes) -or
       $hashes['resources/update-public.xml'] -cne (Get-WhaleSha256 $keyBytes)){throw 'Build inputs changed during packaging.'}
    $zip=[IO.Compression.ZipFile]::OpenRead("$staged.zip")
    try {
        if($zip.Entries.Count -ne $names.Length){throw 'Unexpected source archive entry count.'}
        for($i=0;$i -lt $names.Length;$i++){
            $entry=$zip.Entries[$i]
            if($entry.FullName -cne $names[$i]){throw 'Unexpected source archive entry name.'}
            $stream=$entry.Open()
            try {if((Get-WhaleSha256 $stream) -cne $hashes[$names[$i]]){throw 'Source archive content mismatch.'}}
            finally {$stream.Dispose()}
        }
    } finally {$zip.Dispose()}

    $h3=(Get-FileHash -LiteralPath "$staged.zip" -Algorithm SHA256).Hash.ToLowerInvariant()
    $binaryLines=@("$h1  $setup","$h2  $portable")
    $lines=$binaryLines+@("$h3  $source")
    if(!$version.Contains('-beta.')){
        $lines+=@("$(Get-WhaleSha256 $manifest)  manifest.json","$(Get-WhaleSha256 $signature)  manifest.sig")
    }
    foreach($name in $source,$sums){
        $target=Join-Path $outDir $name
        if(Test-Path -LiteralPath $target){Assert-WhalePackagePath $target}
    }
    # If publication is interrupted, leave two valid binary hashes rather
    # than an old checksum pointing to a replaced archive.
    [IO.File]::WriteAllLines("$staged.bin",$binaryLines,[Text.Encoding]::ASCII)
    [IO.File]::WriteAllLines("$staged.all",$lines,[Text.Encoding]::ASCII)
    [IO.File]::Move("$staged.bin",(Join-Path $outDir $sums),$true)
    [IO.File]::Move("$staged.zip",(Join-Path $outDir $source),$true)
    [IO.File]::Move("$staged.all",(Join-Path $outDir $sums),$true)
    "Verified signed v$version binaries and $($names.Length) source files."
    $lines
} finally {
    foreach($handle in $handles.Values){$handle.Dispose()}
    foreach($temp in "$staged.zip","$staged.bin","$staged.all"){[IO.File]::Delete($temp)}
}
