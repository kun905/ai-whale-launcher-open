[CmdletBinding()]param()
$ErrorActionPreference='Stop'
Set-Location (Join-Path $PSScriptRoot '..')
$temporary=Join-Path $env:TEMP ('AIWhalePackageTest-'+[Guid]::NewGuid().ToString('N'))
$installed=Join-Path $temporary '我的 应用\AI Whale 安装器'
$portable=Join-Path $temporary 'portable'
$settings=(Get-Content -LiteralPath dist/manifest.json -Raw|ConvertFrom-Json)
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
$setup=(Resolve-Path -LiteralPath "dist/AI-Whale-Launcher-$version-windows-x64-setup.exe").Path
$zip=(Resolve-Path -LiteralPath "dist/AI-Whale-Launcher-$version-windows-x64-portable.zip").Path
& ./build/app/Suite.exe verify | Select-Object -Last 1
if($LASTEXITCODE){throw 'Unsigned or invalid test package'}
New-Item -ItemType Directory -Path $temporary | Out-Null
Expand-Archive -LiteralPath $zip -DestinationPath $portable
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
    $run=Start-Process -FilePath $setup -WindowStyle Hidden -PassThru -ArgumentList "/S /D=$installed" -Wait
    if($run.ExitCode -ne 0){throw "Setup failed $($run.ExitCode)"}
    if(!(Test-Path $uninstall) -or !(Test-Path $desktop) -or !(Test-Path $start)){throw 'Registration failed'}
    if((Get-ItemPropertyValue -LiteralPath $uninstall -Name DisplayVersion) -ne $version){throw 'Installed version mismatch'}
    if((Get-ItemPropertyValue -LiteralPath $uninstall -Name InstallLocation) -ne $installed){throw 'Custom install path not registered'}
    foreach($link in @($start,$desktop)){
        if((New-Object -ComObject WScript.Shell).CreateShortcut($link).TargetPath -ne (Join-Path $installed 'AIWhaleLauncher.exe')){throw 'Custom path shortcut mismatch'}
    }
    $upgrade=Start-Process -FilePath $setup -WindowStyle Hidden -PassThru -ArgumentList "/S" -Wait
    if($upgrade.ExitCode -or (Get-ItemPropertyValue -LiteralPath $uninstall -Name InstallLocation) -ne $installed){throw 'Upgrade did not reuse existing location'}
    'Custom install path, upgrade, shortcut targets and directory protection passed'
    Test-WhalePackage $installed 'installed'
}finally{
    $uninstaller=Join-Path $installed 'Uninstall.exe'
    if((Test-Path -LiteralPath $uninstaller) -and (Resolve-Path -LiteralPath $installed).Path.StartsWith($temporary+'\')){
        $run=Start-Process -FilePath $uninstaller -WindowStyle Hidden -ArgumentList "/S" -PassThru -Wait
        if($run.ExitCode){throw 'Uninstall failed'}
        foreach($f in @($start,$desktop,$uninstall,(Join-Path $installed 'AIWhaleLauncher.exe'))){
            if(Test-Path -LiteralPath $f){throw 'Uninstallation check failed'}
        }
        'Installed shortcuts, registry, launch and uninstall checks passed'
    }
}
