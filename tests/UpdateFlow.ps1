# SPDX-License-Identifier: AGPL-3.0-only
# Build two disposable, isolated launchers, exercise the production handoff,
# worker and replacement paths, then verify that the new process actually ran.
# No release signing key, network, real installation or user registry writes.
[CmdletBinding()]param([string]$Cache="$env:LOCALAPPDATA/AIWhaleBuild")
$ErrorActionPreference='Stop'
Set-Location (Join-Path $PSScriptRoot '..')
if(!(Test-Path build/app/AIWhaleLauncher.exe)){throw 'Run build.ps1 -TestOnly first.'}
$nsis=Join-Path $Cache 'nsis-3.11/makensis.exe'
if(!(Test-Path $nsis)){throw 'NSIS 3.11 is required for the setup fixture.'}
$id=[Guid]::NewGuid().ToString('N')
$root=Join-Path $env:TEMP "whale-update-qa-$id"
$release=Join-Path $root 'release'
$folder=Join-Path $root '更新 测试'
$exe=Join-Path $folder 'AIWhaleLauncher.exe'
$local=Join-Path $root 'local'
[void](New-Item -ItemType Directory -Path $release,$folder,$local)
$fw="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$utf8=[Text.UTF8Encoding]::new($false)
function Write-FixtureSource([string]$Name,[string]$Text){
    [IO.File]::WriteAllText((Join-Path $root $Name),$Text,$utf8)
}
function Build-FixtureProgram([string]$Out,[string[]]$Inputs){
    & "$fw\csc.exe" /nologo /platform:x64 /codepage:65001 /optimize+ "/out:$Out" @Inputs
    if($LASTEXITCODE){throw "Cannot compile fixture $Out"}
}
# Mock old and new application entry points. The new process records its
# working directory and PID, so the test can check the restart.
Write-FixtureSource 'Next.cs' @'
using System.IO;
using System.Diagnostics;
using System.Reflection;
[assembly:AssemblyFileVersion("42.2.1.7")]
[assembly:AssemblyProduct("AI Whale 启动器")]
[assembly:AssemblyCompany("AI Whale")]
class Next {
    static void Main(){
        File.AppendAllText("reopened.txt",Process.GetCurrentProcess().Id+" "+Directory.GetCurrentDirectory()+"\n");
    }
}
'@
Write-FixtureSource 'Host.cs' @'
using System;
using System.IO;
using System.Threading;
using System.Diagnostics;
namespace AIWhale {
    class Host {
        static int Main(string[] args){
            const string tag="v42.2.1";
            bool portable=args[0]=="portable";
            var exe=Process.GetCurrentProcess().MainModule.FileName;
            string dest=UpdateTarget.Destination(exe,portable);
            string source=Path.Combine(Path.GetDirectoryName(dest),"release");
            var raw=File.ReadAllBytes(Path.Combine(source,"manifest.json"));
            var sig=File.ReadAllBytes(Path.Combine(source,"manifest.sig"));
            var manifest=Updates.VerifyManifest(raw,sig,tag);
            string payload=Updates.FileName(tag,portable);
            var bytes=File.ReadAllBytes(Path.Combine(source,payload));
            string dir=Updates.SaveVerified(tag,portable,bytes,manifest);
            if(args[1]=="signature")sig[0]^=1;
            if(args[1]=="payload")File.AppendAllText(Path.Combine(dir,payload),"tampered");
            UpdateTarget.WriteNew(Path.Combine(dir,"manifest.json"),raw);
            UpdateTarget.WriteNew(Path.Combine(dir,"manifest.sig"),sig);
            try{UpdateHandoff.Start(dir,tag,portable,dest,CancellationToken.None);}
            catch(Notice){return args[1]=="ok"?10:0;}
            if(args[1]!="ok")return 11;
            // The worker must stay idle until this exact process has exited.
            Thread.Sleep(450);
            if(File.Exists(Path.Combine(dest,"reopened.txt")) || IO.HashFile(exe)!=args[2])return 12;
            return 0;
        }
    }
}
'@
$payload=@('WebView2Loader.dll','Microsoft.Web.WebView2.WinForms.dll','Microsoft.Web.WebView2.Core.dll',
    'Tomlyn.dll','Newtonsoft.Json.dll','libzstd.dll','使用说明.txt','只读检查.cmd','项目路径预览.cmd','LICENSE','NOTICE.md','licenses')
Copy-Item -LiteralPath 'packaging/只读检查.cmd','packaging/项目路径预览.cmd' -Destination $release
foreach($n in $payload){if(!$n.EndsWith('.cmd')){Copy-Item -LiteralPath "build/app/$n" -Destination $release -Recurse}}
Build-FixtureProgram "$release\AIWhaleLauncher.exe" @('/target:winexe',"$root\Next.cs")
[IO.File]::WriteAllText("$release\portable.txt",'AI Whale Launcher 42.2.1 - Windows x64',$utf8)
$zip="$release\AI-Whale-Launcher-42.2.1-windows-x64-portable.zip"
$setup="$release\AI-Whale-Launcher-42.2.1-windows-x64-setup.exe"
$zipItems=@($payload+'AIWhaleLauncher.exe'+'portable.txt'|ForEach-Object { Join-Path $release $_ })
Compress-Archive -LiteralPath $zipItems -DestinationPath $zip
# An isolated setup with a hard-coded test-only destination. No shortcuts or
# registry changes. Release payload and NSIS /S /D= execution are real.
$nsi=@'
Unicode true
!include "LogicLib.nsh"
RequestExecutionLevel user
Name "Update test"
OutFile "__SETUP__"
Section
    IfSilent +3
    SetErrorLevel 2
    Quit
    StrCmp $INSTDIR "__TARGET__" +3
    SetErrorLevel 3
    Quit
    SetOutPath "$INSTDIR"
    File "__SRC__\AIWhaleLauncher.exe"
    File "__SRC__\*.dll"
    File "__SRC__\LICENSE"
    File "__SRC__\NOTICE.md"
    File "__SRC__\使用说明.txt"
    FileOpen $0 "$INSTDIR\Uninstall.exe" w
    FileWrite $0 "fixture"
    FileClose $0
    FileOpen $0 "$INSTDIR\registration.txt" w
    FileWrite $0 "42.2.1"
    FileClose $0
    SetOutPath "$INSTDIR\licenses"
    File "__SRC__\licenses\*.txt"
SectionEnd
'@
Write-FixtureSource 'Fixture.nsi' ($nsi.Replace('__SETUP__',$setup).Replace('__TARGET__',$folder).Replace('__SRC__',$release))
& $nsis /V2 /INPUTCHARSET UTF8 "$root\Fixture.nsi"
if($LASTEXITCODE){throw 'Cannot compile isolated setup'}
$manifest=[ordered]@{tag='v42.2.1';portable=(Get-FileHash $zip).Hash.ToLower();setup=(Get-FileHash $setup).Hash.ToLower()} |ConvertTo-Json -Compress
$raw=$utf8.GetBytes($manifest)
$rsa=[Security.Cryptography.RSA]::Create(3072)
try{
    Write-FixtureSource 'public.xml' ($rsa.ToXmlString($false))
    $sig=$rsa.SignData($raw,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)
    [IO.File]::WriteAllBytes("$release\manifest.json",$raw)
    [IO.File]::WriteAllBytes("$release\manifest.sig",$sig)
}finally{$rsa.Dispose()}
# Compile the original helpers against test-only directory, public key,
# registry reader and mutex name. No bypass switches in production binaries.
$common=[IO.File]::ReadAllText((Resolve-Path 'src/Common.cs'))
$common=$common.Replace('Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AIWhale","Launcher")','@"'+$local+'"')
if(!$common.Contains('Root = @"'+$local+'"')){throw 'Test root is not isolated'}
Write-FixtureSource 'Common.cs' $common
$target=[IO.File]::ReadAllText((Resolve-Path 'src/UpdateTarget.cs')).Replace('Local\AIWhaleLauncher.Updating','Local\WhaleTest.'+$id)
Write-FixtureSource 'UpdateTarget.cs' $target
$build=[IO.File]::ReadAllText((Resolve-Path 'src/Build.cs')) -replace 'Version="[^"]+"','Version="1.2.3"' -replace 'Numeric="[^"]+"','Numeric="1.2.3.5"'
Write-FixtureSource 'Build.cs' $build
$install=[IO.File]::ReadAllText((Resolve-Path 'src/InstalledUpdate.cs'))
$reader=@'
        static Registration Read(bool beta){
            if(beta)throw new InvalidDataException();
            string p=@"__TARGET__";
            return new Registration{Folder=p,Publisher="AI Whale",Title=Name,Icon=Path.Combine(p,UpdateTarget.Launcher),
                Version=File.ReadAllText(Path.Combine(p,"registration.txt")),
                Uninstaller="\""+Path.Combine(p,"Uninstall.exe")+"\""};
        }
'@
$install=$install.Substring(0,$install.IndexOf('        static Registration Read('))+$reader.Replace('__TARGET__',$folder)+[Environment]::NewLine+$install.Substring($install.IndexOf('        static bool Same('))
$install=$install.Substring(0,$install.IndexOf('        static void RestoreVersion('))+'        static void RestoreVersion(string f,string p,string v){throw new IOException();}'+[Environment]::NewLine+$install.Substring($install.IndexOf('        static void Install('))
if($install.Contains('RegistryKey') -or $install.Contains('Registry.')){throw 'Unexpected registry code in fixture'}
Write-FixtureSource 'InstalledUpdate.cs' $install
$worker=[IO.File]::ReadAllText((Resolve-Path 'src/UpdateWorker.cs')).Replace('StartPosition=FormStartPosition.CenterScreen','ShowInTaskbar=false,Location=new Point(-9000,-9000),StartPosition=FormStartPosition.Manual')
Write-FixtureSource 'UpdateWorker.cs' $worker
$files=@('/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:System.Security.dll','/r:System.IO.Compression.dll',
    '/r:System.Web.Extensions.dll',"/resource:$root\public.xml,publicKey",'/win32manifest:resources\app.manifest',
    "$root\Build.cs","$root\Common.cs","$root\UpdateTarget.cs","$root\InstalledUpdate.cs",'src\Updates.cs')
Build-FixtureProgram "$root\worker.exe" (@('/target:winexe')+$files+@("$root\UpdateWorker.cs",'src\PortableUpdate.cs'))
Build-FixtureProgram "$root\parent.exe" (@('/target:exe',"/resource:$root\worker.exe,updater")+$files+@("$root\Host.cs",'src\UpdateHandoff.cs'))
$old=(Get-FileHash "$root\parent.exe").Hash.ToLower()
$new=(Get-FileHash "$release\AIWhaleLauncher.exe").Hash
foreach($mode in 'portable','setup'){
    $dir=if($mode -eq 'portable'){Join-Path $root '便携 测试'}else{$folder}
    [void][IO.Directory]::CreateDirectory($dir)
    $launcher=Join-Path $dir 'AIWhaleLauncher.exe'
    Copy-Item -LiteralPath "$root\parent.exe" -Destination $launcher
    if($mode -eq 'portable'){
        [IO.File]::WriteAllText("$dir\portable.txt",'AI Whale Launcher 1.2.3 - Windows x64',$utf8)
    }else{
        [IO.File]::WriteAllText("$dir\registration.txt",'1.2.3',$utf8)
        [IO.File]::WriteAllText("$dir\Uninstall.exe",'fixture',$utf8)
    }
    [IO.File]::WriteAllText("$dir\preserved.txt",'my file',$utf8)
    foreach($case in 'signature','payload','ok'){
        $child=Start-Process -FilePath $launcher -WorkingDirectory $dir -WindowStyle Hidden -ArgumentList "$mode $case $old" -PassThru
        if(!$child.WaitForExit(45000) -or $child.ExitCode){throw "$mode $case handshake failed $($child.ExitCode)"}
        if($case -ne 'ok'){
            if((Get-FileHash $launcher).Hash -ne $old -or (Test-Path "$dir\reopened.txt")){throw "Unexpected replacement $case"}
            "PASS $mode refuses modified $case before handoff"
            continue
        }
        for($i=0;$i -lt 200 -and !(Test-Path "$dir\reopened.txt");$i++){Start-Sleep -Milliseconds 100}
        Start-Sleep -Milliseconds 300
        $record=@(Get-Content -LiteralPath "$dir\reopened.txt")
        if($record.Count -ne 1 -or !$record[0].EndsWith(" $dir") -or $record[0].StartsWith("$($child.Id) ") -or
            (Get-FileHash $launcher).Hash -ne $new -or (Get-Content "$dir\preserved.txt") -ne 'my file'){
            throw "Restart validation failed for $mode"
        }
        "PASS $mode waited for the parent, replaced its files and opened the new executable exactly once"
    }
}
