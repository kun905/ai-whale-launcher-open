[CmdletBinding()]
param([string]$Cache="$env:LOCALAPPDATA/AIWhaleBuild",[switch]$Sign,[switch]$TestOnly,[switch]$PortableOnly,[switch]$LocalBeta,[switch]$Candidate)
if($Candidate -and ($LocalBeta -or $PortableOnly -or $TestOnly)){throw 'Use -Candidate alone or with -Sign.'}
if($PortableOnly -and ($Sign -or $TestOnly)){throw 'Use -PortableOnly by itself.'}
if($LocalBeta -and ($TestOnly -or $PortableOnly)){throw 'Use -LocalBeta alone or with -Sign.'}
if($TestOnly -and $Sign){throw 'A test-only build has no release manifest to sign.'}
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
Set-Location $PSScriptRoot
$Cache=[IO.Path]::GetFullPath($Cache,$PSScriptRoot)
$fw="$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319"
$csc="$fw/csc.exe"
$utf8=[Text.UTF8Encoding]::new($false)
$buildInfo=[IO.File]::ReadAllText("$PSScriptRoot/src\Build.cs")
$version=[regex]::Match($buildInfo,'Version="(\d+\.\d+\.\d+(?:-beta\.\d+)?)"').Groups[1].Value
$numeric=[regex]::Match($buildInfo,'Numeric="(\d+\.\d+\.\d+\.\d+)"').Groups[1].Value
if(!$numeric){throw 'Missing numeric file version'}
if(!$version){throw 'version missing'}
$isBeta=$version.Contains('-beta.')
if($LocalBeta -and !$isBeta){throw '-LocalBeta requires a beta build.'}
if($Candidate -and $isBeta){throw 'Use -LocalBeta to build beta versions.'}
foreach($dir in @('build','build/app','dist',$Cache)){[IO.Directory]::CreateDirectory([IO.Path]::GetFullPath($dir,$PSScriptRoot))|Out-Null}
function Get-PinnedPackage([string]$Name,[string]$Archive,[string[]]$Urls,[string]$Hash){
    $file=Join-Path $Cache $Archive
    if(!(Test-Path -LiteralPath $file) -or (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $Hash){
        $partial=$file+'.'+[Guid]::NewGuid().ToString('N')+'.part'
        $ok=$false
        try {
            foreach($url in $Urls){
                try {
                    Invoke-WebRequest -Uri $url -UserAgent "AIWhaleLauncher-Build/$version" -Headers @{Accept='application/zip'} -OutFile $partial -TimeoutSec 75
                    if((Get-FileHash -LiteralPath $partial -Algorithm SHA256).Hash -ne $Hash){continue}
                    [IO.File]::Move($partial,$file,$true)
                    $ok=$true
                    break
                } catch {Write-Warning "Cannot download and verify $Name from $url"}
            }
        } finally {if(Test-Path -LiteralPath $partial){Remove-Item -LiteralPath $partial}}
        if(!$ok){throw "Could not obtain $Archive with SHA256 $Hash. Supply the verified file in $Cache."}
    }
    $destination=Join-Path $Cache $Name
    if(!(Test-Path -LiteralPath $destination)){
        if($Name -eq 'nsis-3.11'){$destination=$Cache}
        [IO.Compression.ZipFile]::ExtractToDirectory($file,$destination)
    }
}
Get-PinnedPackage webview webview.zip 'https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/1.0.4402.50/microsoft.web.webview2.1.0.4402.50.nupkg' CE932A5FC2E49A050839434EEC3D31F8FF0B7CB8E2FFCC79CB541B256F4B1F2B
Get-PinnedPackage tomlyn tomlyn.nupkg 'https://api.nuget.org/v3-flatcontainer/tomlyn/0.19.0/tomlyn.0.19.0.nupkg' 4CFC3A2B5273375154C864A900D1EEE650D6DA614DD6C8346A930D28C3815FEF
Get-PinnedPackage json-13.0.4 json-13.0.4.nupkg 'https://api.nuget.org/v3-flatcontainer/newtonsoft.json/13.0.4/newtonsoft.json.13.0.4.nupkg' F09081D457405BAF35A973FA0C50D6BF272ED683F2568C5A620A49DA952F6529
Get-PinnedPackage zstd-1.5.7 zstd-1.5.7.zip 'https://github.com/facebook/zstd/releases/download/v1.5.7/zstd-v1.5.7-win64.zip' ACB4E8111511749DC7A3EBEDCA9B04190E37A17AFEB73F55D4425DBF0B90FAD9
$lib="$Cache/webview/lib/net462"
$bin="$PSScriptRoot/build/app"
foreach($dll in @("$lib/Microsoft.Web.WebView2.Core.dll","$lib/Microsoft.Web.WebView2.WinForms.dll","$Cache/webview/runtimes/win-x64/native/WebView2Loader.dll","$Cache/tomlyn/lib/netstandard2.0/Tomlyn.dll")){
    Copy-Item -LiteralPath $dll -Destination "$bin/" -Force
}
if(!(Test-Path "$bin/licenses")){New-Item -Path "$bin/licenses" -ItemType Directory|Out-Null}
Copy-Item -LiteralPath "$Cache/json-13.0.4/lib/net45/Newtonsoft.Json.dll","$Cache/zstd-1.5.7/zstd-v1.5.7-win64/dll/libzstd.dll" -Destination "$bin/" -Force
Copy-Item -LiteralPath 'licenses/WebView2.txt','licenses/Tomlyn.txt','licenses/Codex-App-Manager.txt','licenses/NSIS.txt','licenses/Newtonsoft.Json.txt','licenses/Zstandard.txt' -Destination "$bin/licenses/" -Force
Copy-Item -LiteralPath 'LICENSE','NOTICE.md','packaging/使用说明.txt' -Destination "$bin/" -Force
$js=(@('codex-plus.js','motion.js','app.js') | ForEach-Object { [IO.File]::ReadAllText("$PSScriptRoot/ui/$_").Replace([string][char]13,'') }) -join ([string][char]10+";"+[string][char]10)
$hash=[Convert]::ToBase64String([Security.Cryptography.SHA256]::HashData($utf8.GetBytes($js)))
$html=[IO.File]::ReadAllText("$PSScriptRoot/ui/index.html").Replace('__CSS__',[IO.File]::ReadAllText("$PSScriptRoot/ui/style.css")).Replace('__JS__',$js).Replace('__SCRIPT_HASH__',$hash).Replace('__VERSION__',$version)
[IO.File]::WriteAllText("$PSScriptRoot/build/index.html",$html,$utf8)
$common=@('/nologo','/platform:x64','/optimize+','/codepage:65001','/r:System.Security.dll','/r:System.Web.Extensions.dll','/win32manifest:resources\app.manifest','src\Build.cs','src\Common.cs')
& $csc /target:exe /out:build\WhaleAuth.exe @common src\Helper.cs
if($LASTEXITCODE){throw 'Credential helper build failed'}
$video=@('src\VideoApi.cs','src\VideoDownload.cs','src\VideoJobs.cs','src\VideoGrant.cs')
$videoTools=@('src\VideoMcp.cs','src\VideoConsent.cs','src\VideoLocal.cs','src\VideoUploads.cs')
& $csc /target:exe /out:build\WhaleVideoMcp.exe @common @video /r:System.Windows.Forms.dll /r:System.Drawing.dll @videoTools
if($LASTEXITCODE){throw 'Video MCP build failed'}
$updater=@('/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:System.IO.Compression.dll','/resource:resources\update-public.xml,publicKey','/win32icon:resources\whale.ico','src\Updates.cs','src\UpdateTarget.cs','src\InstalledUpdate.cs','src\PortableUpdate.cs')
& $csc /target:winexe /out:build\WhaleUpdate.exe @common @updater src\UpdateWorker.cs
if($LASTEXITCODE){throw 'Update helper build failed'}
$main=@('/r:System.Windows.Forms.dll','/r:System.Drawing.dll',"/r:$fw/netstandard.dll",'/r:build\app\Tomlyn.dll','/r:build\app\Microsoft.Web.WebView2.WinForms.dll','/r:build\app\Microsoft.Web.WebView2.Core.dll','/resource:build\index.html,ui','/resource:build\WhaleAuth.exe,auth','/resource:resources\update-public.xml,publicKey','/win32icon:resources\whale.ico','src\Settings.cs','src\Updates.cs','src\Desktop.cs','src\MainForm.cs','src\Actions.cs','src\Program.cs')
$main+=@('/resource:build\WhaleUpdate.exe,updater','src\UpdateTarget.cs','src\UpdateHandoff.cs','src\InstalledUpdate.cs')
$main+=@('/r:System.IO.Compression.dll','/r:System.Xml.Linq.dll','src\Official.cs','src\Catalog.cs','src\Packages.cs')
$main+=@('src\Setup.cs','src\SignIn.cs','src\CodexAppServer.cs','src\Language.cs','src\CuratedMarket.cs','src\MarketArchive.cs','src\MarketPages.cs')
$main+=@('/r:build\app\Newtonsoft.Json.dll','src\History.cs','src\HistoryFile.cs','src\HistoryZstd.cs','src\HistorySources.cs')
$main+=@('src\ProjectReader.cs','src\ProjectSource.cs','src\ProjectSidebar.cs','src\ProjectSync.cs')
$main+=@('src\Timeline.cs','src\TimelineStore.cs')
$main+=@('src\HistoryDiagnostics.cs','src\DiagnosticIndex.cs','src\DiagnosticPages.cs','src\DiagnosticActions.cs')
$main+=@('src\AnonymousReport.cs','src\MarkdownExport.cs','src\ExportFile.cs')
$main+=@('src\ProjectPreview.cs','src\PreviewActions.cs')
$main+=@('src\Discovery.cs','src\Deployment.cs')
$main+=@('src\Installations.cs','src\ProgramChoices.cs','src\LaunchIdentity.cs','src\AccountUsage.cs','src\RelayAccount.cs')
$main+=@('src\NativeHistory.cs','src\SharedAuth.cs','src\SharedConfig.cs')
$main+=@('src\SwitchOperation.cs','src\SwitchProcesses.cs','src\SwitchPreflight.cs')
$main+=@('src\Tray.cs','src\Restart.cs','src\CodexUpdates.cs')
$main+=@('src\LocaleChild.cs','src\OfflineChinese.cs','/resource:resources\offline-zh.js,offlineChinese')
$nativeRoot=Join-Path $PSScriptRoot 'native'
$nativeExe=Join-Path $nativeRoot 'target/release/WhaleHistory.exe'
$imageExe=Join-Path $nativeRoot 'target/release/WhaleImageMcp.exe'
& cargo build --manifest-path "$nativeRoot/Cargo.toml" --release --locked --target-dir "$nativeRoot/target"
if($LASTEXITCODE){throw 'Native helper build failed'}
if($Sign){
    # Verify both native helpers with the same linker and release profile that
    # produced the embedded binaries. Do not open any real Codex history.
    & cargo test --manifest-path "$nativeRoot/Cargo.toml" --release --locked --target-dir "$nativeRoot/target" -- --test-threads=2
    if($LASTEXITCODE){throw 'Native release checks failed before signing.'}
}
Copy-Item -LiteralPath "$nativeRoot/THIRD_PARTY_NOTICES.txt" -Destination "$bin/licenses/CodexPlusNative.txt" -Force
if(!(Test-Path -LiteralPath $nativeExe)){throw 'Missing native/target/release/WhaleHistory.exe. Run cargo build --release in native first.'}
$main+=@("/resource:$nativeExe,history")
if(!(Test-Path -LiteralPath $imageExe)){throw 'Missing native image MCP helper'}
$main+=$video
$main+=@('/resource:build\WhaleVideoMcp.exe,videoMcp','src\VideoRegistration.cs','src\VideoActions.cs')
$main+=@("/resource:$imageExe,imageMcp",'src\ImageMcp.cs','src\ImageMcpConfig.cs')
$main+=@('src\ImageAccount.cs','src\ImageRegistration.cs','src\ImageLaunch.cs','src\ImageActions.cs')
& $csc /target:winexe /out:build\app\AIWhaleLauncher.exe @common @main
if($LASTEXITCODE){throw 'Launcher build failed'}
if(Test-Path tests\Suite.cs){
    $main+=$videoTools
    $main+=@('tests\VideoTests.cs','tests\VideoLocalTests.cs','tests\VideoUploadTests.cs','tests\ImageAccountTests.cs','tests\ImageRegistrationTests.cs')
    $main+=@('tests\TrayTests.cs','tests\RestartProcessTests.cs','tests\CodexUpdateTests.cs')
    $main+=@('tests\OfflinePreferenceTests.cs','tests\OfflineChineseTests.cs','tests\TestScratch.cs')
    $main+=@("/r:$fw/WPF/UIAutomationClient.dll","/r:$fw/WPF/UIAutomationTypes.dll","/r:$fw/WPF/WindowsBase.dll")
    & $csc /target:exe /main:AIWhale.Suite /out:build\app\Suite.exe @common @main src\PortableUpdate.cs tests\PortableUpdateTests.cs tests\InstalledUpdateTests.cs tests\UpdateTests.cs tests\Suite.cs tests\HistoryTests.cs tests\Compatibility.cs tests\Projects.cs tests\TimelineTests.cs tests\LegacyImportTests.cs tests\SharedHistoryTests.cs tests\SharedAuthTests.cs tests\DiagnosticTests.cs tests\PreflightTests.cs tests\SwitchTests.cs tests\InstallationTests.cs tests\LaunchTests.cs tests\UsageTests.cs tests\PreviewTests.cs tests\ExportTests.cs tests\ReportTests.cs tests\MarketPageTests.cs tests\MarketSafetyTests.cs tests\ImageMcpTests.cs tests\ImageMcpConfigTests.cs
    if($LASTEXITCODE){throw 'Test build failed'}
    & "$bin/Suite.exe"
    if($LASTEXITCODE){throw 'Test failed'}
    if($Sign){
        & "$bin/Suite.exe" update
        if($LASTEXITCODE){throw 'Update and installer checks failed before signing.'}
        & "$PSScriptRoot/tests/m76/InstallerPolicy.ps1"
    }
} elseif($Sign){
    throw 'A signed build requires tests/Suite.cs to verify this build.'
}
if($TestOnly){return}
function New-WhalePortablePackage([string]$Destination) {
    [IO.File]::WriteAllText("$bin/portable.txt","AI Whale Launcher $version - Windows x64",$utf8)
    Copy-Item -LiteralPath 'packaging/只读检查.cmd','packaging/项目路径预览.cmd' -Destination "$bin/" -Force
    $files='AIWhaleLauncher.exe','WebView2Loader.dll','Microsoft.Web.WebView2.WinForms.dll','Microsoft.Web.WebView2.Core.dll','Tomlyn.dll','Newtonsoft.Json.dll','libzstd.dll','使用说明.txt','只读检查.cmd','项目路径预览.cmd','portable.txt','licenses','LICENSE','NOTICE.md'
    $exact=@($files|ForEach-Object{Join-Path $bin $_})
    Compress-Archive -LiteralPath $exact -DestinationPath $Destination -Force
}
# Derive the output channel from the compiled version even when -LocalBeta
# was omitted. NSIS and all manifest operations must use the same directory.
$output=Join-Path $PSScriptRoot 'dist'
if($isBeta -or $PortableOnly -or $Candidate){
    $output=Join-Path $output "v$version"
    [IO.Directory]::CreateDirectory($output)|Out-Null
    if((Get-Item -LiteralPath $output -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){
        throw 'The versioned output directory must not be a link.'
    }
}
$prefix="AI-Whale-Launcher-$version-windows-x64"
$setup="$prefix-setup.exe"
$portable="$prefix-portable.zip"
$setupFile=Join-Path $output $setup
$zip=Join-Path $output $portable
$manifestPath=Join-Path $output 'manifest.json'
$signaturePath=Join-Path $output 'manifest.sig'
$sumsPath=Join-Path $output 'SHA256SUMS.txt'

# Invalidate the prior release metadata before replacing either package,
# including when only the portable archive is rebuilt.
foreach($file in @($signaturePath,$manifestPath,$sumsPath)){
    if(Test-Path -LiteralPath $file -PathType Leaf){Remove-Item -LiteralPath $file -Force}
}
if($PortableOnly){
    New-WhalePortablePackage $zip
    Get-FileHash -LiteralPath $zip
    return
}
$mirrors=@('master.dl.sourceforge.net','netix.dl.sourceforge.net','downloads.sourceforge.net')
$urls=@($mirrors | ForEach-Object {"https://$_/project/nsis/NSIS%203/3.11/nsis-3.11.zip"})
Get-PinnedPackage nsis-3.11 nsis.zip $urls C7D27F780DDB6CFFB4730138CD1591E841F4B7EDB155856901CDF5F214394FA1
$defines=@("/DVERSION=$version","/DNUMERIC=$numeric")
if($isBeta){$defines+=@('/DWH_BETA','/DWH_LOCAL_BETA')}
if($Candidate){$defines+='/DWH_CANDIDATE'}
& "$Cache/nsis-3.11/makensis.exe" /V2 /WX /INPUTCHARSET UTF8 @defines packaging/installer.nsi
if($LASTEXITCODE){throw 'Installer build failed'}
New-WhalePortablePackage $zip
$h1=(Get-FileHash -LiteralPath $setupFile -Algorithm SHA256).Hash.ToLowerInvariant()
$h2=(Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
$manifest=[ordered]@{tag="v$version";setup=$h1;portable=$h2}|ConvertTo-Json -Compress
[IO.File]::WriteAllText($manifestPath,$manifest,$utf8)
@("$h1  $setup","$h2  $portable") | Set-Content -Encoding ascii -LiteralPath $sumsPath
$artifacts=@($setupFile,$zip,$manifestPath,$sumsPath)
if($Sign){
    try {
        & "$PSScriptRoot/tools/Sign.ps1" -Manifest $manifestPath
        & "$bin/Suite.exe" verify $output
        if($LASTEXITCODE){throw 'Signed manifest or release package verification failed.'}
        $artifacts+=$signaturePath
    } catch {
        if(Test-Path -LiteralPath $signaturePath -PathType Leaf){Remove-Item -LiteralPath $signaturePath -Force}
        throw
    }
}
Get-Item -LiteralPath $artifacts | Select-Object Name,Length
