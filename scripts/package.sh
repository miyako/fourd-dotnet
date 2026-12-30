#!/bin/bash
# Makes the package for all platforms from the libraries in artifacts/native,
# and fails if one is missing.
#
#   scripts/package.sh [SIGNED]
#
# Builds the assemblies, or with SIGNED takes those that are already in
# src/Fourd.Data/bin/Release and replaces each .dll with the signed copy in that
# directory, which has win-x64/fourdnative.dll and lib/*/Fourd.Data.dll.
set -euo pipefail
cd "$(dirname "$0")/.."
bin=src/Fourd.Data/bin/Release
frameworks="net8.0 net10.0"
assemblies=${1:+$1/lib}
assemblies=${assemblies:-$bin}
if [ $# -gt 0 ]; then
	for framework in $frameworks; do
		test -s "$bin/$framework/Fourd.Data.dll"
		cp "$assemblies/$framework/Fourd.Data.dll" "$bin/$framework/"
	done
	mkdir -p artifacts/native/win-x64
	cp "$1/win-x64/fourdnative.dll" artifacts/native/win-x64/
	dotnet restore src/Fourd.Data
else
	dotnet build src/Fourd.Data -c Release
fi
rm -rf artifacts/package artifacts/unpacked
dotnet pack src/Fourd.Data -c Release --no-build -o artifacts/package

# The package has exactly these files.
unzip -q artifacts/package/Fourd.Data.*.nupkg -d artifacts/unpacked
unzip -qn artifacts/package/Fourd.Data.*.snupkg 'lib/*' -d artifacts/unpacked
for file in osx-arm64/libfourdnative.dylib osx-x64/libfourdnative.dylib linux-x64/libfourdnative.so \
	linux-arm64/libfourdnative.so win-x64/fourdnative.dll; do
	test -s "artifacts/native/$file"
	cmp "artifacts/native/$file" "artifacts/unpacked/runtimes/${file%/*}/native/${file#*/}"
done
for framework in $frameworks; do
	cmp "$assemblies/$framework/Fourd.Data.dll" "artifacts/unpacked/lib/$framework/Fourd.Data.dll"
	python3 scripts/check-symbols.py "artifacts/unpacked/lib/$framework/Fourd.Data"
done
(cd artifacts/package && sha256sum -- * >SHA256SUMS && cat SHA256SUMS)
