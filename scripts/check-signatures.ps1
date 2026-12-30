# Fails unless every .dll in a package has a valid signature of the publisher,
# with a timestamp. Only on Windows.
#
#   scripts/check-signatures.ps1 PACKAGE
param([Parameter(Mandatory = $true)][string]$Package)

$ErrorActionPreference = 'Stop'
$publisher = 'CN=株式会社フォーディー・ジャパン, O=株式会社フォーディー・ジャパン, L=渋谷区, S=Tokyo-to, C=JP'
$least = 3 # fourdnative.dll, and Fourd.Data.dll for each .NET

Add-Type -AssemblyName System.IO.Compression.FileSystem
$directory = Join-Path ([IO.Path]::GetTempPath()) ([IO.Path]::GetRandomFileName())
[IO.Compression.ZipFile]::ExtractToDirectory((Resolve-Path -LiteralPath $Package).ProviderPath, $directory)
try {
    $files = @(Get-ChildItem -LiteralPath $directory -Recurse -File -Force | Where-Object Extension -eq '.dll')
    $wrong = 0
    foreach ($file in $files) {
        $signature = Get-AuthenticodeSignature -LiteralPath $file.FullName
        $problem = if ($signature.Status -ne 'Valid') { "$($signature.Status)" }
        elseif ($signature.SignerCertificate.Subject -cne $publisher) { "signed by $($signature.SignerCertificate.Subject)" }
        elseif (-not $signature.TimeStamperCertificate) { 'no timestamp' }
        if ($problem) { $wrong++ }
        Write-Host "$([IO.Path]::GetRelativePath($directory, $file.FullName)): $(if ($problem) { $problem } else { 'signed' })"
    }
    if ($files.Count -lt $least) { throw "$Package has $($files.Count) .dll files, not $least or more" }
    if ($wrong) { throw "$wrong of $($files.Count) .dll files in $Package are not signed as they should be" }
}
finally {
    Remove-Item -LiteralPath $directory -Recurse -Force
}
