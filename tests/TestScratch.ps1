# SPDX-License-Identifier: AGPL-3.0-only
# Offline checks for the test hosts. Only use freshly created private directories.
#requires -Version 7.0
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
if(!$IsWindows){throw 'Windows junction support is required.'}
if(!('TestScratch' -as [type])){Add-Type -Path (Join-Path $PSScriptRoot 'TestScratch.cs')}

function Assert-WhaleScratchRoot([string]$Path,[string]$Prefix){
    $item=Get-Item -LiteralPath $Path -Force
    if(!$item.PSIsContainer -or $item.Parent.FullName -ne $base -or
       $item.Name -cnotmatch ('^'+$Prefix+'[0-9a-f]{32}$')){
        throw "Unexpected test directory for $Prefix"
    }
}

$oldTemp=$env:TEMP
$oldTmp=$env:TMP
$workspace=[TestScratch]::new()
$guard=$null
try{
    $base=$workspace.CreateRoot()
    $alternate=Join-Path $base 'alternate'
    [void][IO.Directory]::CreateDirectory($alternate)
    $env:TEMP=$env:TMP=$base
    $guard=[TestScratch]::new()
    $other=$guard.CreateRoot()
    Assert-WhaleScratchRoot $other 'whale-qa-'
    $marker=Join-Path $other 'keep.txt'
    [IO.File]::WriteAllText($marker,'untouched')
    foreach($fail in $false,$true){
        $env:TEMP=$env:TMP=$base
        $owner=[TestScratch]::new()
        try{
            try{
                $root=$owner.CreateRoot()
                $original=$owner.CreateOriginal()
                $update=$owner.CreateUpdateRoot()
                Assert-WhaleScratchRoot $root 'whale-qa-'
                Assert-WhaleScratchRoot $original 'whale-qa-original-'
                Assert-WhaleScratchRoot $update 'whale-update-qa-'
                [void](New-Item -ItemType Junction -Path (Join-Path $root 'linked') -Target $other)
                $deep=Join-Path $root ('lang-window\'+('runtime\'*24))
                [void][IO.Directory]::CreateDirectory($deep)
                [IO.File]::WriteAllText((Join-Path $deep 'marker.txt'),'deep profile')
                $env:TEMP=$env:TMP=$alternate
                $decoy=Join-Path $alternate ([IO.Path]::GetFileName($root))
                [void][IO.Directory]::CreateDirectory($decoy)
                if($fail){throw 'Simulated test failure'}
            }finally{$owner.Dispose()}
        }catch{
            if(!$fail -or $_.Exception.Message -ne 'Simulated test failure'){throw}
        }
        foreach($path in $root,$original,$update){
            if(Test-Path -LiteralPath $path){throw "Leaked test directory $path"}
        }
        if([IO.File]::ReadAllText($marker) -cne 'untouched'){throw 'Junction target changed'}
        if(!(Test-Path -LiteralPath $decoy)){throw 'Unowned directory removed'}
    }
    $guard.Dispose()
    $guard=$null
    if(Test-Path -LiteralPath $other){throw 'Second owner did not release its own root'}
    'PASS independent roots, long paths, junction isolation, TEMP changes and exceptional exit'
}finally{
    $env:TEMP=$oldTemp
    $env:TMP=$oldTmp
    if($guard){$guard.Dispose()}
    $workspace.Dispose()
}
