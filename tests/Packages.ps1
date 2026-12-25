[CmdletBinding()]param([switch]$FromBeta1,[switch]$Candidate,[switch]$From033,[switch]$FromBeta2)
$ErrorActionPreference='Stop'
Set-Location (Join-Path $PSScriptRoot '..')
$temporary=Join-Path $env:TEMP ('AIWhalePackageTest-'+[Guid]::NewGuid().ToString('N'))
$installed=Join-Path $temporary '我的 应用\AI Whale 安装器'
$portable=Join-Path $temporary 'portable'
$build=[IO.File]::ReadAllText((Resolve-Path 'src/Build.cs'))
$target=[regex]::Match($build,'Version="(\d+\.\d+\.\d+(?:-beta\.\d+)?)"').Groups[1].Value
if(!$target){throw 'Missing build version'}
if($Candidate -and $target.Contains('-beta.')){throw 'Candidate packages require a stable version'}
$release=if($target.Contains('-beta.') -or $Candidate){"dist/v$target"}else{'dist'}
$settings=Get-Content -LiteralPath "$release/manifest.json" -Raw | ConvertFrom-Json
if($settings.tag -cne "v$target"){throw 'Wrong release manifest'}
$previous=$null
$oldVersion='0.4.0-beta.1'
if($From033 -or $FromBeta2){
    if(!$Candidate -or $FromBeta1 -or ($From033 -and $FromBeta2) -or $target -ne '0.4.0'){throw 'Select either -From033 or -FromBeta2 with the v0.4.0 candidate'}
    $oldVersion='0.3.3'
    $previous=(Resolve-Path 'dist/v0.3.3/AI-Whale-Launcher-0.3.3-windows-x64-setup.exe').Path
    $oldZip=(Resolve-Path 'dist/v0.3.3/AI-Whale-Launcher-0.3.3-windows-x64-portable.zip').Path
    if((Get-FileHash -LiteralPath $previous).Hash -ne '2b445a8f2823616b57e179cdbd00e3d3314df74b97f2e12dc4e95ff8d523c9db' -or
       (Get-FileHash -LiteralPath $oldZip).Hash -ne '11d1f4e7329b3463ce8fda6f2ed409a9187659d45c520683ba39aa078a27849f'){throw 'Unexpected v0.3.3 files'}
}
if($FromBeta2){
    # Register v0.3.3 in a temporary stable folder, then run the Beta updater.
    $workerVersion='0.4.0-beta.2'
    $betaSetup=(Resolve-Path 'dist/v0.4.0-beta.2/AI-Whale-Launcher-0.4.0-beta.2-windows-x64-setup.exe').Path
    $oldZip=(Resolve-Path 'dist/v0.4.0-beta.2/AI-Whale-Launcher-0.4.0-beta.2-windows-x64-portable.zip').Path
    if((Get-FileHash -LiteralPath $betaSetup).Hash -ne 'b1d3e6415e50902c104830bae19d480c770748eeab6aaf34d6f0e3428e6b0d34' -or
       (Get-FileHash -LiteralPath $oldZip).Hash -ne '28e73e41392774253b8a52edab4cab1fa228f79fcf15bae99d94d89dedbf3a03'){throw 'Unexpected v0.4.0-beta.2 files'}
    $betaFolder=Join-Path $temporary '测试版 Beta'
    $betaKey='HKCU:/Software/Microsoft/Windows/CurrentVersion/Uninstall/AIWhaleLauncherBeta'
    $betaLinks=@('Programs','Desktop') | ForEach-Object {Join-Path ([Environment]::GetFolderPath($_)) 'AI Whale 启动器 测试版.lnk'}
    foreach($file in @($betaKey,"$env:LOCALAPPDATA/Programs/AI Whale Launcher Beta")+$betaLinks){
        if(Test-Path -LiteralPath $file){throw 'Beta test would overlap an existing installation or shortcut'}
    }
}else{$workerVersion=$oldVersion}
if($FromBeta1){
    if($target -ne '0.4.0-beta.2'){throw 'Use this upgrade fixture only with v0.4.0-beta.2'}
    $previous=(Resolve-Path 'dist/v0.4.0-beta.1/AI-Whale-Launcher-0.4.0-beta.1-windows-x64-setup.exe').Path
    if((Get-FileHash -LiteralPath $previous).Hash -ne '25fb5ad82dc374bf57f8d62ddac5bcfe4b0f09aa4d816c568e81feb1cae2d446'){throw 'Unknown previous build'}
}
$version=$settings.tag.Substring(1)
$beta=$version.Contains('-beta.')
$suffix=if($beta){'Beta'}else{''}
$linkName=if($beta){'AI Whale 启动器 测试版.lnk'}else{'AI Whale 启动器.lnk'}
$desktop=Join-Path ([Environment]::GetFolderPath('Desktop')) $linkName
$start=Join-Path ([Environment]::GetFolderPath('Programs')) $linkName
$uninstall='HKCU:/Software/Microsoft/Windows/CurrentVersion/Uninstall/AIWhaleLauncher'+$suffix
foreach($file in @($temporary,$start,$desktop,$uninstall,("$env:LOCALAPPDATA/Programs/AI Whale Launcher "+$suffix).Trim())){
    if(Test-Path -LiteralPath $file){throw "Test must not overlap an existing installation or shortcut."}
}
$setup=(Resolve-Path -LiteralPath "$release/AI-Whale-Launcher-$version-windows-x64-setup.exe").Path
$zip=(Resolve-Path -LiteralPath "$release/AI-Whale-Launcher-$version-windows-x64-portable.zip").Path
& ./build/app/Suite.exe verify $release | Select-Object -Last 1
if($LASTEXITCODE){throw 'Unsigned or invalid test package'}
$stateRoot=Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'AIWhale\Launcher'
$stateBefore=@{}
function Assert-WhaleImageTestIdle {
    if(Get-Process -Name AIWhaleLauncher,WhaleUpdate,WhaleImageMcp -ErrorAction SilentlyContinue){throw 'Launcher is in use'}
    foreach($name in 'image-owner.dpapi','image-access.dpapi','image-choice.dpapi'){
        $path=Join-Path $stateRoot $name
        $digest=''
        if(Test-Path -LiteralPath $path){
            # A normal, successful disable leaves an encrypted empty object.
            # Never allow active, unreadable or customized data into this test.
            $item=Get-Item -LiteralPath $path -Force
            if($item.PSIsContainer -or $item.LinkType -or $item.Length -gt 16384){throw 'Unexpected image state'}
            $raw=[IO.File]::ReadAllBytes($path)
            $body=[Security.Cryptography.ProtectedData]::Unprotect($raw,$null,[Security.Cryptography.DataProtectionScope]::CurrentUser)
            try{if($body.Length -ne 2 -or $body[0] -ne 123 -or $body[1] -ne 125){throw 'Active image state; use a clean test account'}}
            finally{[Array]::Clear($body,0,$body.Length)}
            $digest=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($raw))
        }
        if($stateBefore.ContainsKey($name) -and $stateBefore[$name] -ne $digest){throw 'Image state changed during test'}
        $stateBefore[$name]=$digest
    }
}
function Invoke-WhaleSetup([string]$Executable,[string]$Arguments,[bool]$ExpectSuccess=$true){
    $run=Start-Process -FilePath $Executable -WindowStyle Hidden -PassThru -ArgumentList $Arguments -Wait
    if(($run.ExitCode -eq 0) -ne $ExpectSuccess){throw "Unexpected installer exit $($run.ExitCode) for $Arguments"}
}
Assert-WhaleImageTestIdle
$sentinel=$null
New-Item -ItemType Directory -Path $temporary | Out-Null
"Package fixture $temporary"
function Invoke-WhalePreviousUpdater([string]$Folder,[string]$Kind,[string]$Expected=$Folder){
    $file=Join-Path $Folder '自留.txt'
    Set-Content -LiteralPath $file -Value 'keep'
    try{
        & "$temporary\PreviousUpdater.exe" $Kind $Folder (Resolve-Path -LiteralPath $release).Path $workerVersion $Expected
        if($LASTEXITCODE -ne 0 -or (Get-Content -LiteralPath $file) -ne 'keep'){throw "Old $Kind updater failed"}
    }finally{
        if((Get-Content -LiteralPath $file) -eq 'keep'){Remove-Item -LiteralPath $file}
    }
}
function Invoke-WhaleBetaUpgrade {
    Assert-WhaleImageTestIdle
    try{
        Invoke-WhaleSetup $betaSetup "/S /D=$betaFolder"
        if((Get-ItemPropertyValue -LiteralPath $betaKey -Name InstallLocation) -ne $betaFolder){throw 'Beta fixture location mismatch'}
        $betaExe=Join-Path $betaFolder 'AIWhaleLauncher.exe'
        $betaHash=(Get-FileHash -LiteralPath $betaExe).Hash
        Invoke-WhalePreviousUpdater $betaFolder 'setup' $installed
        if((Get-FileHash -LiteralPath $betaExe).Hash -ne $betaHash -or
           (Get-ItemPropertyValue -LiteralPath $betaKey -Name DisplayVersion) -ne $workerVersion){throw 'Stable update changed Beta'}
        foreach($shortcut in $betaLinks){
            if(!(Test-Path -LiteralPath $shortcut) -or (New-Object -ComObject WScript.Shell).CreateShortcut($shortcut).TargetPath -ne $betaExe){throw 'Beta shortcut changed'}
        }
        'PASS Beta updated the existing stable installation and preserved Beta'
    }finally{
        $betaUninstaller=Join-Path $betaFolder 'Uninstall.exe'
        if((Test-Path -LiteralPath $betaUninstaller) -and (Resolve-Path -LiteralPath $betaFolder).Path.StartsWith($temporary+'\') -and
            (Get-ItemPropertyValue -LiteralPath $betaKey -Name InstallLocation) -eq $betaFolder){
            Assert-WhaleImageTestIdle
            Invoke-WhaleSetup $betaUninstaller '/S'
        }
        foreach($file in @($betaKey,(Join-Path $betaFolder 'AIWhaleLauncher.exe'))+$betaLinks){
            if(Test-Path -LiteralPath $file){throw 'Test Beta entry or file still present'}
        }
    }
}
if($From033 -or $FromBeta2){
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /codepage:65001 "/out:$temporary\PreviousUpdater.exe" tests\PreviousUpdater.cs
    if($LASTEXITCODE){throw 'Cannot compile updater compatibility test'}
    Expand-Archive -LiteralPath $oldZip -DestinationPath $portable
    Invoke-WhalePreviousUpdater $portable 'portable'
}else{Expand-Archive -LiteralPath $zip -DestinationPath $portable}
function Test-WhalePackage([string]$Folder,[string]$Kind) {
    $exe=Join-Path $Folder 'AIWhaleLauncher.exe'
    if((Get-FileHash -LiteralPath $exe).Hash -ne (Get-FileHash -LiteralPath 'build/app/AIWhaleLauncher.exe').Hash){throw 'Exe hash mismatch'}
    foreach($dll in @('Newtonsoft.Json.dll','libzstd.dll')){
        if((Get-FileHash -LiteralPath "$Folder/$dll").Hash -ne (Get-FileHash -LiteralPath "build/app/$dll").Hash){throw 'Invalid history dependency'}
    }
    foreach($notice in @('LICENSE','NOTICE.md','licenses/Newtonsoft.Json.txt','licenses/Zstandard.txt','licenses/CodexPlusNative.txt')){
        $original=if($notice -eq 'licenses/CodexPlusNative.txt'){'native/THIRD_PARTY_NOTICES.txt'}else{$notice}
        if((Get-FileHash -LiteralPath "$Folder/$notice").Hash -ne (Get-FileHash -LiteralPath $original).Hash){throw 'Missing distribution notices'}
    }
    $test=Join-Path $Folder 'Packaged.exe'
    & "$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /platform:x64 /r:System.Windows.Forms.dll /r:System.Drawing.dll "/out:$test" tests\Packaged.cs
    if($LASTEXITCODE){throw 'Test host did not build'}
    $run=Start-Process -FilePath $test -WindowStyle Hidden -PassThru -ArgumentList $Kind -WorkingDirectory $Folder -RedirectStandardOutput "$temporary/$Kind.log"
    if(!$run.WaitForExit(32000)){throw 'Test host timed out'}
    Get-Content "$temporary/$Kind.log"
    if($run.ExitCode){throw 'Window or bridge did not load'}
    Remove-Item -LiteralPath $test
}
Test-WhalePackage $portable 'portable'
try{
    $occupied=Join-Path $temporary 'Other software'
    New-Item -ItemType Directory -Path $occupied|Out-Null
    Set-Content -LiteralPath "$occupied/Uninstall.exe" -Value 'placeholder'
    $bad=Start-Process -FilePath $setup -WindowStyle Hidden -PassThru -ArgumentList "/S /D=$occupied" -Wait
    if(!$bad.ExitCode -or (Get-Content -LiteralPath "$occupied/Uninstall.exe") -ne 'placeholder' -or (Test-Path "$occupied/AIWhaleLauncher.exe")){throw 'Nonempty installation directory not protected'}
    Assert-WhaleImageTestIdle
    if($previous){
        Invoke-WhaleSetup $previous "/S /D=$installed"
        if((Get-ItemPropertyValue -LiteralPath $uninstall -Name DisplayVersion) -ne $oldVersion){throw 'Previous package was not installed'}
        $oldHash=(Get-FileHash -LiteralPath "$installed/AIWhaleLauncher.exe").Hash
        $lock=[IO.File]::Open("$installed/Tomlyn.dll",'Open','Read','None')
        try{Invoke-WhaleSetup $setup '/S' $false}finally{$lock.Dispose()}
        if($oldHash -ne (Get-FileHash -LiteralPath "$installed/AIWhaleLauncher.exe").Hash -or
           (Get-ItemPropertyValue -LiteralPath $uninstall -Name DisplayVersion) -ne $oldVersion){throw 'Busy upgrade changed the previous installation'}
        if($FromBeta2){Invoke-WhaleBetaUpgrade}
        elseif($From033){Invoke-WhalePreviousUpdater $installed 'setup'}
        else{Invoke-WhaleSetup $setup '/S'}
        "PASS existing $oldVersion preserved on sharing violation, then upgraded in place"
    }else{
        Invoke-WhaleSetup $setup "/S /D=$installed"
    }
    if(!(Test-Path $uninstall) -or !(Test-Path $desktop) -or !(Test-Path $start)){throw 'Registration failed'}
    if((Get-ItemPropertyValue -LiteralPath $uninstall -Name DisplayVersion) -ne $version){throw 'Installed version mismatch'}
    if((Get-ItemPropertyValue -LiteralPath $uninstall -Name InstallLocation) -ne $installed){throw 'Custom install path not registered'}
    foreach($link in @($start,$desktop)){
        if((New-Object -ComObject WScript.Shell).CreateShortcut($link).TargetPath -ne (Join-Path $installed 'AIWhaleLauncher.exe')){throw 'Custom path shortcut mismatch'}
    }
    $moved=Join-Path $temporary 'Other empty path'
    Invoke-WhaleSetup $setup "/S /D=$moved" $false
    if((Test-Path "$moved/AIWhaleLauncher.exe") -or (Get-ItemPropertyValue -LiteralPath $uninstall -Name InstallLocation) -ne $installed){throw 'Setup orphaned the earlier installation'}
    $alias=Join-Path $temporary 'shared-dll'
    New-Item -Path $alias -ItemType HardLink -Target "$installed/Tomlyn.dll" | Out-Null
    try{Invoke-WhaleSetup $setup '/S' $false}finally{Remove-Item -LiteralPath $alias}
    $sentinel=Join-Path $installed '用户自留文件.txt'
    Set-Content -LiteralPath $sentinel -Value 'preserve'
    Invoke-WhaleSetup $setup '/S'
    $custom=Join-Path $temporary $linkName
    $shell=New-Object -ComObject WScript.Shell
    $link=$shell.CreateShortcut($custom)
    $link.TargetPath=Join-Path $installed 'AIWhaleLauncher.exe'
    $link.Arguments='--user-choice'
    $link.Save()
    $helper=Join-Path $portable 'AIWhaleLauncher.exe'
    Invoke-WhaleSetup $helper ('--owns-shortcut "'+$installed+'" "'+$custom+'"') $false
    Invoke-WhaleSetup $helper ('--owns-shortcut "'+$installed+'" "'+$desktop+'"')
    'PASS different installation path, hard link and customized shortcut protected'
    if((Get-ItemPropertyValue -LiteralPath $uninstall -Name InstallLocation) -ne $installed){throw 'Upgrade did not reuse existing location'}
    'Custom install path, upgrade, shortcut targets and directory protection passed'
    Test-WhalePackage $installed 'installed'
    if(!(Test-Path -LiteralPath "$installed/Uninstall.exe" -PathType Leaf)){throw 'Missing registered uninstaller'}
}finally{
    $uninstaller=Join-Path $installed 'Uninstall.exe'
    if((Test-Path -LiteralPath $uninstaller) -and (Resolve-Path -LiteralPath $installed).Path.StartsWith($temporary+'\') -and
        (Get-ItemPropertyValue -LiteralPath $uninstall -Name InstallLocation) -eq $installed){
        Assert-WhaleImageTestIdle
        $run=Start-Process -FilePath $uninstaller -WindowStyle Hidden -ArgumentList "/S" -PassThru -Wait
        if($run.ExitCode){throw 'Uninstall failed'}
        foreach($f in @($start,$desktop,$uninstall,(Join-Path $installed 'AIWhaleLauncher.exe'))){
            if(Test-Path -LiteralPath $f){throw 'Uninstallation check failed'}
        }
        if($sentinel -and (Get-Content -LiteralPath $sentinel) -ne 'preserve'){throw 'Uninstall removed an unrelated file'}
        if($sentinel -and @(Get-ChildItem -LiteralPath $installed -Recurse -Force -File |
             Where-Object {$_.FullName -ne $sentinel}).Count){throw 'Uninstall left managed files behind'}
        'Installed shortcuts, registry, launch and uninstall checks passed'
    }
}
if(Test-Path -LiteralPath $uninstall){throw 'Test installation is still registered'}
Assert-WhaleImageTestIdle
$fixture=Get-Item -LiteralPath $temporary -Force
if($fixture.Parent.FullName -ne (Resolve-Path -LiteralPath $env:TEMP).Path.TrimEnd('\') -or
   $fixture.Name -cnotmatch '^AIWhalePackageTest-[a-f0-9]{32}$' -or
   ($fixture.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
   @(Get-ChildItem -LiteralPath $fixture.FullName -Recurse -Force -Attributes ReparsePoint).Count){
    throw 'Refusing to clean an unexpected test path'
}
Remove-Item -LiteralPath $fixture.FullName -Force -Recurse
