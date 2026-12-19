[CmdletBinding()]
param([switch]$Initialize, [string]$Manifest)
$ErrorActionPreference='Stop'
$pub=Join-Path $PSScriptRoot '../resources/update-public.xml'
$container=[Security.Cryptography.CspParameters]::new(24)
if(!$env:AIWHALE_SIGNING_CONTAINER){throw 'For signed builds, choose a local Windows key container in AIWHALE_SIGNING_CONTAINER.'}
$container.KeyContainerName=$env:AIWHALE_SIGNING_CONTAINER
if($Initialize) {
    if(Test-Path -LiteralPath $pub){throw 'Public key already exists. This command never replaces it.'}
    $container.Flags=[Security.Cryptography.CspProviderFlags]::UseNonExportableKey
} else {
    $container.Flags=[Security.Cryptography.CspProviderFlags]::UseExistingKey
}
$rsa=[Security.Cryptography.RSACryptoServiceProvider]::new(3072,$container)
try {
    $rsa.PersistKeyInCsp=$true
    if($Initialize){
        [IO.File]::WriteAllText($pub,$rsa.ToXmlString($false),[Text.UTF8Encoding]::new($false))
        return
    }
    if([IO.File]::ReadAllText($pub).Trim() -cne $rsa.ToXmlString($false)){throw 'Signer mismatch'}
    $file=(Resolve-Path -LiteralPath $Manifest).Path
    $bytes=[IO.File]::ReadAllBytes($file)
    $oid=[Security.Cryptography.CryptoConfig]::MapNameToOID('SHA256')
    $signature=$rsa.SignData($bytes,$oid)
    if(!$rsa.VerifyData($bytes,$oid,$signature)){throw 'Manifest signature invalid'}
    [IO.File]::WriteAllBytes([IO.Path]::ChangeExtension($file,'sig'),$signature)
} finally {
    $rsa.Dispose()
}
