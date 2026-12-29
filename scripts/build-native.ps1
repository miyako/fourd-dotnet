# Builds the native library for Windows x64 where the .NET projects look for
# it: artifacts\native\win-x64. OpenSSL and the C runtime are linked in.
#   scripts\build-native.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$prefix = if ($env:OPENSSL_PREFIX) { $env:OPENSSL_PREFIX } else { "$root\artifacts\openssl\win-x64" }
Push-Location $root
try {
	& "$PSScriptRoot\build-openssl.ps1" $prefix
	Set-Location $root
	$build = 'artifacts\build\win-x64'
	if (Test-Path $build) { Remove-Item -Recurse -Force $build }
	cmake -S src/native -B $build -A x64 "-DOPENSSL_ROOT_DIR=$prefix"
	if ($LASTEXITCODE) { throw 'cmake failed' }
	cmake --build $build --config Release -j 4
	if ($LASTEXITCODE) { throw 'the build failed' }
	$library = "$build\Release\fourdnative.dll"

	$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
	$dumpbin = & $vswhere -latest -products * -find 'VC\Tools\MSVC\**\bin\Hostx64\x64\dumpbin.exe' | Select-Object -First 1
	$needed = & $dumpbin /nologo /dependents $library | Select-String '^\s+(\S+\.dll)$' | ForEach-Object { $_.Matches[0].Groups[1].Value }
	"needs: $needed"
	if ($needed | Where-Object { $_ -match '^(vcruntime|msvcp|ucrtbase|api-ms-win-crt|libssl|libcrypto)' }) { throw 'the library needs more than Windows' }
	$foreign = & $dumpbin /nologo /exports $library | Select-String '^\s+\d+\s+[0-9A-F]+\s+[0-9A-F]+\s+(\S+)' |
		ForEach-Object { $_.Matches[0].Groups[1].Value } | Where-Object { $_ -notmatch '^fdn_' }
	if ($foreign) { throw "these must not be exported: $foreign" }

	New-Item -ItemType Directory -Force artifacts\native\win-x64 | Out-Null
	Copy-Item $library artifacts\native\win-x64\
	Get-ChildItem artifacts\native\win-x64
}
finally {
	Pop-Location
}
