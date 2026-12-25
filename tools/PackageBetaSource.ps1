#requires -Version 7.4
[CmdletBinding()]param()
$ErrorActionPreference='Stop'
& "$PSScriptRoot/PackageSource.ps1" -BetaOnly
