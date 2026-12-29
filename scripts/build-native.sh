#!/bin/bash
# Builds the native library for this machine, on macOS or Linux, where the
# .NET projects look for it: artifacts/native/RID.
#
#   scripts/build-native.sh [--sanitize]
#
# OpenSSL is linked in. It comes from OPENSSL_PREFIX, or is built once below
# artifacts/. --sanitize builds with ASan and UBSan into artifacts/sanitized.
set -euo pipefail
cd "$(dirname "$0")/.."
case $(uname -m) in
	arm64 | aarch64) arch=arm64 ;;
	*) arch=x64 ;;
esac
output=artifacts/native
flags=
if [ "${1:-}" = --sanitize ]; then
	output=artifacts/sanitized
	flags=-DFOURD_SANITIZE=ON
fi
if [ "$(uname)" = Darwin ]; then
	rid=osx-$arch
	file=libfourdnative.dylib
	export MACOSX_DEPLOYMENT_TARGET=${MACOSX_DEPLOYMENT_TARGET:-13.0}
else
	rid=linux-$arch
	file=libfourdnative.so
fi
prefix=${OPENSSL_PREFIX:-$PWD/artifacts/openssl/$rid}
scripts/build-openssl.sh "$prefix"

build=artifacts/build/$rid${flags:+-sanitized}
rm -rf "$build"
cmake -S src/native -B "$build" -DOPENSSL_ROOT_DIR="$prefix" ${flags:+$flags}
cmake --build "$build" -j4
library=$build/$file

if [ "$(uname)" = Darwin ]; then
	exported=$(nm -gU "$library" | awk '{print $3}' | sed 's/^_//')
	needed=$(otool -L "$library" | tail -n +3 | awk '{print $1}' | grep -v '^/usr/lib/' || true)
	[ -n "$flags" ] || strip -x "$library"
else
	exported=$(nm -D --defined-only "$library" | awk '{print $3}' | sed 's/@.*//' | grep -v '^FOURDNATIVE' || true)
	needed=$(objdump -p "$library" | awk '/NEEDED/ {print $2}' | grep -Ev '^(libc|libpthread|libdl|libm|ld-linux.*)\.so' || true)
	[ -n "$flags" ] || strip --strip-unneeded "$library"
	glibc=$(objdump -T "$library" | grep -o 'GLIBC_[0-9.]*' | sort -Vu | tail -1)
	echo "newest glibc needed: $glibc"
	if [ -n "${GLIBC_LIMIT:-}" ] && [ "$(printf '%s\n' "$glibc" "GLIBC_$GLIBC_LIMIT" | sort -V | tail -1)" != "GLIBC_$GLIBC_LIMIT" ]; then
		echo "the library needs a newer glibc than $GLIBC_LIMIT" >&2
		exit 1
	fi
fi
if grep -v '^fdn_' <<<"$exported"; then
	echo "these must not be exported" >&2
	exit 1
fi
if [ -n "$needed" ] && [ -z "$flags" ]; then
	echo "the library needs more than the system: $needed" >&2
	exit 1
fi
mkdir -p "$output/$rid"
cp "$library" "$output/$rid/"
ls -l "$output/$rid"
