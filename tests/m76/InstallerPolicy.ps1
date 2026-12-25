# SPDX-License-Identifier: AGPL-3.0-only
# Source-only guards. No setup, executables, registry access or temporary files.
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$source=[IO.File]::ReadAllText((Join-Path $root 'packaging/installer.nsi'))
$updater=[IO.File]::ReadAllText((Join-Path $root 'src/InstalledUpdate.cs'))
$program=[IO.File]::ReadAllText((Join-Path $root 'src/Program.cs'))
$product=[regex]::Match($updater,'const string Name\s*=\s*"([^"]+)"').Groups[1].Value
$betaTitle=[regex]::Match($updater,'info\.Title!=Name\+\(beta\?"([^"]+)"').Groups[1].Value

function Assert-WhalePolicy([bool]$Condition,[string]$Reason) {
    if(-not $Condition){throw "Installer policy failed - $Reason"}
}

function Get-WhaleBlock([string]$Text,[string]$Start,[string]$End) {
    $pattern='(?ms)^'+[regex]::Escape($Start)+'[^\r\n]*\r?\n(.*?)^'+[regex]::Escape($End)+'[ \t]*\r?$'
    $hits=[regex]::Matches($Text,$pattern)
    Assert-WhalePolicy ($hits.Count -eq 1) "expected one $Start"
    return $hits[0].Groups[1].Value
}

function Assert-WhaleSequence([string]$Text,[string[]]$Steps) {
    $at=0
    foreach($step in $Steps){
        $index=$Text.IndexOf($step,$at,[StringComparison]::Ordinal)
        Assert-WhalePolicy ($index -ge 0) "missing or misplaced step $step"
        $at=$index+$step.Length
    }
}

# The updater is the authority for backup and rollback. Both NSIS sections
# must manage exactly those files, with no recursive deletes or wildcards.
$payloadSpec=[regex]::Match($updater,'(?s)string\[\]\s+Payload\s*=\s*\{(.*?)\};').Groups[1].Value
Assert-WhalePolicy ($payloadSpec.Contains('UpdateTarget.Launcher')) 'missing updater payload list'
$payload=@('AIWhaleLauncher.exe')+@([regex]::Matches($payloadSpec,'"([^"]+)"') | ForEach-Object { $_.Groups[1].Value })
function Assert-WhalePayload([string[]]$Names,[string]$Kind) {
    $changes=@(Compare-Object -ReferenceObject $payload -DifferenceObject $Names -CaseSensitive)
    Assert-WhalePolicy ($changes.Count -eq 0) "$Kind differs from the rollback inventory"
}

function Test-WhaleInstallerSource([string]$Text) {
    $Text=[regex]::Replace($Text,'(?m)^[ \t]*;[^\r\n]*','')
    $channels=Get-WhaleBlock $Text '!ifdef WH_BETA' '!endif'
    Assert-WhaleSequence $Text @('!ifdef WH_CANDIDATE','!ifdef WH_BETA','!error',
        '!define WH_VERSION_DIR','!ifdef WH_LOCAL_BETA','!define WH_VERSION_DIR','!ifdef WH_VERSION_DIR',
        'OutFile "..\dist\v${VERSION}\AI-Whale-Launcher-${VERSION}-windows-x64-setup.exe"',
        '!else','OutFile "..\dist\AI-Whale-Launcher-${VERSION}-windows-x64-setup.exe"')
    $branches=$channels -split '(?m)^!else\s*$'
    Assert-WhalePolicy ($branches.Count -eq 2) 'beta and stable must be distinct'
    foreach($i in 0,1){
        $beta=($i -eq 0)
        $suffix=if($beta){'Beta'}else{''}
        $folder=('AI Whale Launcher '+$suffix).TrimEnd()
        $title=if($beta){$product+$betaTitle}else{$product}
        $key='Software\Microsoft\Windows\CurrentVersion\Uninstall\AIWhaleLauncher'+$suffix
        foreach($line in @(('!define NAME "'+$title+'"'),('!define FOLDER "'+$folder+'"'),('!define REGKEY "'+$key+'"'))){
            Assert-WhalePolicy ($branches[$i].Contains($line)) "wrong channel value $line"
        }
    }
    Assert-WhaleSequence $Text @('!ifdef WH_LOCAL_BETA','!ifndef WH_BETA','!error',
        'InstallDir "$LOCALAPPDATA\Programs\${FOLDER}"','InstallDirRegKey HKCU "${REGKEY}" "InstallLocation"',
        'RequestExecutionLevel user','AllowSkipFiles off')
    Assert-WhalePolicy ($Text -notmatch '(?im)^\s*(?:RequestExecutionLevel (?!user)|SetRegView (?!32)|SetShellVarContext (?!current)|(?:WriteReg\w+|DeleteReg\w+) (?!HKCU "\${REGKEY}"))') 'unexpected privilege, registry or shell scope'
    $install=Get-WhaleBlock $Text 'Section "${NAME}"' 'SectionEnd'
    $remove=Get-WhaleBlock $Text 'Section "Uninstall"' 'SectionEnd'
    $validate=Get-WhaleBlock $Text 'Function ValidateDirectory' 'FunctionEnd'
    $probe=Get-WhaleBlock $Text 'Function DirectoryLeave' 'FunctionEnd'
    $guard=Get-WhaleBlock $Text '!macro CheckLauncher' '!macroend'
    $worker=Get-WhaleBlock $Text '!macro ExtractWorker' '!macroend'
    $registration=Get-WhaleBlock $Text '!macro CheckRegistration' '!macroend'
    $addLink=Get-WhaleBlock $Text '!macro AddLink' '!macroend'
    $removeLink=Get-WhaleBlock $Text '!macro RemoveLink' '!macroend'

    foreach($callback in '.onInit','un.onInit'){
        $init=Get-WhaleBlock $Text ('Function '+$callback) 'FunctionEnd'
        Assert-WhalePolicy ($init.Contains('!insertmacro CheckLauncher')) "missing guard in $callback"
        if($callback -eq '.onInit'){
            Assert-WhaleSequence $init @('!insertmacro ExtractWorker worker_failed','worker_failed:','SetErrorLevel 2','Abort')
        }
    }
    Assert-WhaleSequence $guard @('SetRegView 32','SetShellVarContext current','Local\AIWhaleLauncher.Installing','Local\AIWhaleLauncher.Main','SetErrorLevel 3','Abort')
    Assert-WhaleSequence $worker @('InitPluginsDir','IfErrors','SetOutPath "$PLUGINSDIR"','IfErrors',
        'File "..\build\app\AIWhaleLauncher.exe"','Tomlyn.dll','Newtonsoft.Json.dll','IfErrors')
    $execs=[regex]::Matches($Text,'(?m)^\s*Exec\w*\s+([^\r\n]+)')
    Assert-WhalePolicy ($execs.Count -eq 3) 'unexpected command in setup or uninstaller'
    foreach($command in $execs){
        Assert-WhalePolicy ($command.Value.Trim().StartsWith('ExecWait ''"$PLUGINSDIR\AIWhaleLauncher.exe" --')) 'worker executed outside private plugin directory'
    }
    Assert-WhaleSequence $validate @('SetOutPath "$PLUGINSDIR"','--check-install-dir "$INSTDIR"','IfErrors done','StrCmp $1 0 0 done','StrCpy $0 ""')
    Assert-WhaleSequence $probe @('Call ValidateDirectory','Abort','CreateDirectory "$INSTDIR"')
    Assert-WhaleSequence $install @('Local\AIWhaleLauncher.Main','Call ValidateDirectory','SetErrorLevel 2','Abort',
        'SetOutPath "$INSTDIR"','IfErrors write_failed','File "', 'WriteUninstaller','IfErrors write_failed',
        'WriteRegStr HKCU','IfErrors write_failed','!insertmacro CheckRegistration write_failed',
        '!insertmacro AddLink "$SMPROGRAMS"','!insertmacro AddLink "$DESKTOP"','!insertmacro ReleaseGuards','SetErrorLevel 0')
    Assert-WhalePolicy ($install -notmatch '(?im)^\s*IfSilent\b|AIWhaleLauncher\.Updating') 'silent updates must validate under the auto-update lock'
    foreach($field in 'InstallLocation','DisplayIcon','UninstallString','DisplayName','Publisher','DisplayVersion'){
        $read='ReadRegStr $0 HKCU "${REGKEY}" "'+$field+'"'
        Assert-WhalePolicy ($registration -match ([regex]::Escape($read)+'\s+StrCmp \$0 [^\r\n]*0 \$\{FAILED\}')) "unchecked ownership field $field"
    }
    Assert-WhaleSequence $remove @('!insertmacro CheckRegistration cleanup_failed','!insertmacro ExtractWorker cleanup_failed',
        '--remove-image-mcp "$INSTDIR"','IfErrors cleanup_failed','StrCmp $1 0 cleanup_done','cleanup_failed:',
        'SetErrorLevel 4','Abort','cleanup_done:','Local\AIWhaleLauncher.Main','!insertmacro CheckRegistration cleanup_failed',
        'SetOutPath "$PLUGINSDIR"','!insertmacro RemoveLink "$SMPROGRAMS"','!insertmacro RemoveLink "$DESKTOP"',
        'Delete "$INSTDIR\', 'IfErrors remove_failed','Delete "$INSTDIR\Uninstall.exe"','IfErrors remove_failed',
        'DeleteRegKey HKCU "${REGKEY}"','!insertmacro ReleaseGuards','SetErrorLevel 0')
    Assert-WhaleSequence $addLink @('${IfNot} ${FileExists}','CreateShortCut "${LOCATION}\${NAME}.lnk" "$INSTDIR\AIWhaleLauncher.exe"')
    Assert-WhaleSequence $removeLink @('${FileExists}','--owns-shortcut "$INSTDIR" "${LOCATION}\${NAME}.lnk"',
        '${IfNot} ${Errors}','${AndIf} $1 == 0','Delete "${LOCATION}\${NAME}.lnk"')
    Assert-WhalePolicy ($Text -notmatch '(?im)^\s*(?:RMDir\s+/|Delete\s+/|(?:File|Delete)\s+.*[*?])') 'unsafe broad or deferred file operation'
    Assert-WhalePolicy ($Text -notmatch '(?im)^\s*RMDir (?!\"\$INSTDIR(?:\\licenses)?\"[ \t]*\r?$)') 'unexpected folder cleanup'
    $files=@()
    $prefix=''
    foreach($line in $install -split '\r?\n'){
        if($line -match '^\s*SetOutPath "\$INSTDIR(\\licenses)?"'){
            $prefix=if($Matches[1]){'licenses\'}else{''}
        }elseif($line -match '^\s*File "([^"]+)"'){
            $files+=($prefix+($Matches[1] -split '\\')[-1])
        }elseif($line -match '^\s*WriteUninstaller "\$INSTDIR\\Uninstall.exe"'){
            $files+='Uninstall.exe'
        }
    }
    $deleted=@([regex]::Matches($remove,'(?m)^\s*Delete "\$INSTDIR\\([^"]+)"') | ForEach-Object {$_.Groups[1].Value})
    Assert-WhalePayload $files 'installation'
    Assert-WhalePayload $deleted 'uninstallation'
    Assert-WhalePolicy ([regex]::Matches($Text,'(?m)^\s*Delete\s').Count -eq ($deleted.Count+2)) 'delete outside payload, shortcut or write probe'
}

Test-WhaleInstallerSource $source
foreach($command in '--check-install-dir','--remove-image-mcp','--owns-shortcut'){
    Assert-WhalePolicy ($program.Contains('"'+$command+'"')) "missing native worker $command"
}
# Ensure these checks detect meaningful regressions, using memory-only copies.
$badCases=@(
    $source.Replace('AIWhaleLauncherBeta"','AIWhaleLauncher"')
    $source.Replace('Call ValidateDirectory','ClearErrors')
    $source.Replace('Call ValidateDirectory',"IfSilent +2"+[Environment]::NewLine+'  Call ValidateDirectory')
    $source.Replace('$PLUGINSDIR\AIWhaleLauncher.exe','$INSTDIR\AIWhaleLauncher.exe')
    $source.Replace('${AndIf} $1 == 0','${AndIf} $1 != 0')
    $source.Replace('Delete "$INSTDIR\Tomlyn.dll"','Delete "$INSTDIR\unowned.txt"')
    $source.Replace('RMDir "$INSTDIR"','RMDir /r "$INSTDIR"')
)
foreach($bad in $badCases){
    $rejected=$false
    try{Test-WhaleInstallerSource $bad}
    catch{if($_.Exception.Message -notlike 'Installer policy failed*'){throw};$rejected=$true}
    Assert-WhalePolicy $rejected 'a deliberately unsafe variant passed'
}
Write-Output "PASS NSIS source policy, both channels, $($payload.Count) owned files and $($badCases.Count) rejected mutations. No setup or registry actions."
