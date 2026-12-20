#!/bin/bash
# Build and run the YFMirror logic tests with Mono (needs mono-mcs, mono-runtime
# and the System.Windows.Forms assembly).
set -ex
cd "$(dirname ${BASH_SOURCE[0]})/.."
OUT=release/work/test-gui
mkdir -p "$OUT"
mcs -target:exe -main:YFMirror.TestRunner \
    -r:System.Windows.Forms.dll -r:System.Drawing.dll \
    -out:"$OUT/yfmirror-tests.exe" \
    app/data/yfmirror/*.cs app/data/yfmirror/tests/TestRunner.cs
mono "$OUT/yfmirror-tests.exe"
