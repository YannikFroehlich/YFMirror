#!/bin/bash
# Builds YFMirror-win64-Setup.exe from the win64 build and the server (needs makensis).
# The name has no version on purpose: the store (yf-apps, windows.tsv) takes the version from the tag.
set -ex
cd "$(dirname ${BASH_SOURCE[0]})"
. build_common
cd .. # root project dir

PAYLOAD_DIR="$WORK_DIR/build-win64/installer-payload"
rm -rf "$PAYLOAD_DIR"
mkdir -p "$PAYLOAD_DIR" "$OUTPUT_DIR"
cp -r "$WORK_DIR/build-win64/dist/." "$PAYLOAD_DIR/"
cp "$WORK_DIR/build-server/server/scrcpy-server" "$PAYLOAD_DIR/"

makensis -WX -INPUTCHARSET UTF8 \
    -DVERSION="${VERSION#v}" \
    -DSOURCE_DIR="$PAYLOAD_DIR" \
    -DICON="$PWD/app/data/icon.ico" \
    -DOUT_FILE="$OUTPUT_DIR/YFMirror-win64-Setup.exe" \
    release/installer.nsi
