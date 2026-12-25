#!/bin/sh
# Builds the Prism parser as a shared library into artifacts/native. The version must match src/Boule.Verneuil/Ast.g.cs.
set -eu
VERSION=1.8.2
SHA256=de088096c9a0e1f298edf2b2a84740ed54d56b5d60b88536f40831599d1116ef
ROOT=$(cd "$(dirname "$0")/.." && pwd)
WORK=$ROOT/artifacts/prism-$VERSION
mkdir -p "$WORK/gem" "$ROOT/artifacts/native"
[ -f "$WORK/prism.gem" ] || curl -fsSL -o "$WORK/prism.gem" "https://rubygems.org/downloads/prism-$VERSION.gem"
echo "$SHA256  $WORK/prism.gem" | sha256sum -c - >/dev/null
tar -xf "$WORK/prism.gem" -C "$WORK"
tar -xzf "$WORK/data.tar.gz" -C "$WORK/gem"
cd "$WORK/gem"
"${CC:-cc}" -O2 -fPIC -shared -DPRISM_EXPORT_SYMBOLS -Iinclude -o "$ROOT/artifacts/native/libprism.so" src/*.c src/util/*.c
echo "built artifacts/native/libprism.so (prism $VERSION)"
