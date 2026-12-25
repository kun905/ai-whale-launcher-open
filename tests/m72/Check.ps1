# SPDX-License-Identifier: AGPL-3.0-only
# Run after build.ps1 -TestOnly. Exercise the bytes actually embedded in the launcher.
[CmdletBinding()]
param([string]$Python,[string]$Codex)
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
if(!$Python){
    $Python=Join-Path $HOME '.cache/codex-runtimes/codex-primary-runtime/dependencies/python/python.exe'
    if(!(Test-Path -LiteralPath $Python)){$Python=(Get-Command python.exe).Source}
}
if(!$Codex){
    $app=Get-AppxPackage OpenAI.Codex | Select-Object -First 1
    if(!$app){throw 'Provide the full path to the Codex CLI with -Codex.'}
    $Codex=Join-Path $app.InstallLocation 'app/resources/codex.exe'
}
$launcher=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Join-Path $root 'build/app/AIWhaleLauncher.exe')))
$stream=$launcher.GetManifestResourceStream('imageMcp')
if(!$stream){throw 'Image MCP missing from launcher.'}
$buffer=[IO.MemoryStream]::new()
try {
    $stream.CopyTo($buffer)
    $bytes=$buffer.ToArray()
} finally {
    $stream.Dispose()
    $buffer.Dispose()
}
$digest=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
$expected=(Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $root 'native/target/release/WhaleImageMcp.exe')).Hash
if($digest -ne $expected){throw 'Launcher and native helper differ. Rebuild before testing.'}
$dir=[IO.Directory]::CreateTempSubdirectory('AI Whale MCP ')
$exe=Join-Path $dir.FullName 'WhaleImageMcp.exe'
try {
    [IO.File]::WriteAllBytes($exe,$bytes)
    if((Get-FileHash -Algorithm SHA256 -LiteralPath $exe).Hash -ne $digest){throw 'Helper copy mismatch.'}
    Write-Output "PASS embedded image MCP SHA256 $digest"
    & $Python -I -B (Join-Path $PSScriptRoot 'stdio.py') --helper $exe
    if($LASTEXITCODE){throw 'Image MCP stdio regression failed.'}
    & $Python -I -B (Join-Path $PSScriptRoot 'probe.py') --codex $Codex --helper $exe
    if($LASTEXITCODE){throw 'Codex app-server image MCP regression failed.'}
} finally {
    if(Test-Path -LiteralPath $exe){Remove-Item -LiteralPath $exe}
    [IO.Directory]::Delete($dir.FullName)
}
