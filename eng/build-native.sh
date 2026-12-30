#!/bin/sh
# Builds the C libraries for all platforms that the packages are for, with Zig (tried with 0.17.1), into artifacts/native/<platform>. ZIG names it if it is not in PATH.
set -eu
cd "$(dirname "$0")/.."
# glibc 2.27 and macOS 14 are the oldest that .NET 11 works with. linux-musl is for Alpine Linux
for platform in linux-x64:x86_64-linux-gnu.2.27 linux-arm64:aarch64-linux-gnu.2.27 linux-musl-x64:x86_64-linux-musl linux-musl-arm64:aarch64-linux-musl osx-x64:x86_64-macos.14.0 osx-arm64:aarch64-macos.14.0 win-x64:x86_64-windows-gnu win-arm64:aarch64-windows-gnu; do
  CC="${ZIG:-zig} cc -s -target ${platform#*:}"
  case $platform in *-musl) CC="$CC -dynamic" ;; esac # otherwise a program has musl in it, and cannot load .NET
  export CC
  eng/build-prism.sh "${platform%%:*}"
  eng/build-rbs.sh "${platform%%:*}"
done
