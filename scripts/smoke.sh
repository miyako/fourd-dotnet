#!/bin/bash
# Runs a new console application that references the package in
# artifacts/package, first as usual and then compiled with Native AOT, and the
# PowerShell example if there is a PowerShell.
#
#   scripts/smoke.sh [CONNECTION_STRING]
#
# The packages go to a cache of their own, so that no earlier build of the
# same version is taken from the user's.
set -euo pipefail
cd "$(dirname "$0")/.."
NUGET_PACKAGES=$PWD/artifacts/smoke/packages
if command -v cygpath >/dev/null; then
	NUGET_PACKAGES=$(cygpath -w "$NUGET_PACKAGES")
fi
export NUGET_PACKAGES
rm -rf artifacts/smoke tests/Smoke/bin tests/Smoke/obj
rid=$(dotnet --info | awk '$1 == "RID:" {print $2; exit}')
rid=${rid%$'\r'}
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)
package=artifacts/package/Fourd.Data.$version.nupkg
# Names are not compressed in a package, and Git for Windows has no unzip.
grep -aoE "runtimes/$rid/native/(lib)?fourdnative\.(dll|dylib|so)" "$package" | sort -u
dotnet run --project tests/Smoke -c Release -- "$@"
dotnet publish tests/Smoke -c Release -r "$rid" -p:PublishAot=true -o artifacts/smoke/aot -v quiet
ls -l artifacts/smoke/aot
artifacts/smoke/aot/Smoke "$@"

if command -v pwsh >/dev/null; then
	artifacts/smoke/aot/Smoke --serve >artifacts/smoke/port &
	server=$!
	trap 'kill $server 2>/dev/null || true' EXIT
	until [ -s artifacts/smoke/port ]; do sleep 0.1; done
	pwsh -NoProfile -File examples/Export-Fourd.ps1 -Package "$package" -Path artifacts/smoke/export.csv \
		-ConnectionString "Host=127.0.0.1;Port=$(tr -d '\r\n' <artifacts/smoke/port);Username=Designer" \
		-Query 'SELECT ID AS ID, label AS LABEL FROM Types'
	cat artifacts/smoke/export.csv
	grep -q '"1","seed"' artifacts/smoke/export.csv
	echo "The PowerShell example works."
fi
