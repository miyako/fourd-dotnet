#!/bin/bash
# Runs the tests with a native library built with ASan and UBSan. The leak
# tests are left out, as they measure the memory that the sanitizers use.
#
#   scripts/build-native.sh --sanitize && scripts/test-sanitized.sh
set -euo pipefail
cd "$(dirname "$0")/.."
work=artifacts/sanitized
library=$(ls "$PWD/$work"/{osx,linux}-*/libfourdnative.* 2>/dev/null || true)
test -n "$library"
if [ "$(uname)" = Darwin ]; then
	variable=DYLD_INSERT_LIBRARIES
	runtime=$(clang -print-file-name=libclang_rt.asan_osx_dynamic.dylib)
else
	variable=LD_PRELOAD
	runtime="$(gcc -print-file-name=libasan.so) $(gcc -print-file-name=libubsan.so)"
fi
dotnet build tests/Fourd.Data.Tests -c Debug -f net10.0 -o "$work/tests"
cp "$library" "$work/tests/"
rm -f "$work"/report.*
# .NET handles some signals itself. The variables are for the test process
# only, which is why they are not exported here.
cat >"$work/tests.runsettings" <<END
<RunSettings><RunConfiguration><EnvironmentVariables>
<$variable>$runtime</$variable>
<ASAN_OPTIONS>detect_leaks=0:handle_segv=0:handle_sigbus=0:handle_sigfpe=0:use_sigaltstack=0:log_path=$PWD/$work/report</ASAN_OPTIONS>
<UBSAN_OPTIONS>halt_on_error=1:print_stacktrace=1:log_path=$PWD/$work/report</UBSAN_OPTIONS>
</EnvironmentVariables></RunConfiguration></RunSettings>
END
result=0
dotnet vstest "$work/tests/Fourd.Data.Tests.dll" --Settings:"$work/tests.runsettings" \
	--TestCaseFilter:"FullyQualifiedName!~LeakTests" --logger:"console;verbosity=minimal" || result=$?
if ls "$work"/report.* 2>/dev/null; then
	cat "$work"/report.*
	exit 1
fi
exit $result
