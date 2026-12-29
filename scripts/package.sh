#!/bin/bash
# Makes the package for all platforms from the libraries in artifacts/native,
# and fails if one is missing.
#
#   scripts/package.sh
set -euo pipefail
cd "$(dirname "$0")/.."
files="osx-arm64/libfourdnative.dylib osx-x64/libfourdnative.dylib linux-x64/libfourdnative.so
linux-arm64/libfourdnative.so win-x64/fourdnative.dll"
for file in $files; do
	test -s "artifacts/native/$file"
done
rm -rf artifacts/package
dotnet pack src/Fourd.Data -c Release -o artifacts/package
for file in $files; do
	unzip -Z1 artifacts/package/Fourd.Data.*.nupkg | grep -qx "runtimes/${file/\//\/native/}"
done
(cd artifacts/package && sha256sum -- * >SHA256SUMS && cat SHA256SUMS)
