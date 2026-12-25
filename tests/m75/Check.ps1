# SPDX-License-Identifier: AGPL-3.0-only
# Offline only. Requires build.ps1 -TestOnly, installed Codex, Python, Cargo
# and a local M7.1 Go checkout with cached dependencies.
[CmdletBinding()]
param([string]$Python, [string]$Codex, [string]$Go, [switch]$Full)
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
if(!$Python){
    $Python=Join-Path $HOME '.cache/codex-runtimes/codex-primary-runtime/dependencies/python/python.exe'
    if(!(Test-Path -LiteralPath $Python)){$Python=(Get-Command python.exe).Source}
}
if(!$Codex){
    $app=Get-AppxPackage OpenAI.Codex | Select-Object -First 1
    if(!$app){throw 'Provide the installed Codex CLI path with -Codex.'}
    $Codex=Join-Path $app.InstallLocation 'app/resources/codex.exe'
}
if(!$Go){
    $Go=Join-Path $root '../.tools/go/bin/go.exe'
    if(!(Test-Path -LiteralPath $Go)){$Go=(Get-Command go.exe).Source}
}
$Go=(Resolve-Path -LiteralPath $Go).Path
$Codex=(Resolve-Path -LiteralPath $Codex).Path
if(!(Test-Path -LiteralPath (Join-Path $root 'build/app/Tomlyn.dll'))){throw 'Run build.ps1 -TestOnly first.'}
$null=Get-Command cargo.exe
foreach($entry in 'workspace_probe','interop','skill_e2e'){
    $options=@('--codex',$Codex)
    if($entry -ne 'workspace_probe'){$options+=@('--go',$Go)}
    if($entry -eq 'interop' -and $Full){$options+='--full'}
    & $Python -I -B (Join-Path $PSScriptRoot "$entry.py") @options
    if($LASTEXITCODE){throw "Offline $entry failed"}
}
Write-Output 'PASS M7.5.1 local delivery offline integration. No paid upstream invoked.'
