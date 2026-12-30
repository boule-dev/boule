#!/bin/sh
# Makes the archive for macOS, Windows or Alpine Linux that Boule downloads when a gem with C files is installed there for the first time. Nothing is published.
#
#   eng/port-c-compiler.sh osx-arm64         on a Mac with Apple silicon. Needs autoconf and Xcode's command line tools
#   eng/port-c-compiler.sh win-x64           on Linux. Needs 7z
#   eng/port-c-compiler.sh linux-musl-x64    on Alpine Linux 3.24 with such a processor, or linux-musl-arm64. Needs these packages:
#                                            apk add autoconf build-base coreutils curl findutils llvm22-libs patchelf tar
#
# What C is compiled to in IL is the same on every system. So nearly everything comes from the archive for Linux, which eng/build-c-compiler.sh makes and
# https://github.com/boule-dev/c-compiler has: Rilica, musl and the headers. Only libLLVM is another one, and extensions that are machine code need a config.h
# of the system.
#
# That for Windows is the same, byte for byte, wherever this runs. That for macOS depends on the Mac: config.h names the version of macOS, and strip and codesign
# are those of Xcode. The one of release 1 was made on macOS 15, by the workflow in that repository. That for Alpine Linux has the libraries of its packages,
# so its checksum is another one when they get newer.
#
# Put the checksum that this prints into SUMS in src/Boule.StandardLibrary/lib/boule/c_compiler.rb, and publish the archive as a file of the release VERSION.
set -eu
ROOT=$(cd "$(dirname "$0")/.." && pwd)
SETTINGS=$ROOT/src/Boule.StandardLibrary/lib/boule/c_compiler.rb
VERSION=$(sed -n 's/^    VERSION = "\(.*\)"$/\1/p' "$SETTINGS")
RUBY=$(sed -n 's/^RUBY=//p' "$ROOT/eng/build-c-compiler.sh")
RUBY_SHA256=$(sed -n 's/^RUBY_SHA256=//p' "$ROOT/eng/build-c-compiler.sh")
# The oldest macOS that .NET 11 works with
export MACOSX_DEPLOYMENT_TARGET=14.0
SYSTEM=$(uname -s)-$(uname -m)
case ${1:-}-$SYSTEM in
    osx-arm64-Darwin-arm64) PLATFORM=arm64-darwin LINUX=aarch64-linux ;;
    win-x64-Linux-*) PLATFORM=x64-mingw-ucrt LINUX=x86_64-linux ;; # for the same processor, as rilica.dll says which one it is for
    linux-musl-x64-Linux-x86_64) PLATFORM=x86_64-linux-musl LINUX=x86_64-linux ;;
    linux-musl-arm64-Linux-aarch64) PLATFORM=aarch64-linux-musl LINUX=aarch64-linux ;;
    *) echo "usage: eng/port-c-compiler.sh osx-arm64 (on such a Mac) | win-x64 (on Linux) | linux-musl-x64 or linux-musl-arm64 (on such an Alpine Linux)" >&2; exit 2 ;;
esac
SUM=sha256sum
command -v sha256sum >/dev/null || SUM="shasum -a 256" # macOS
WORK=$ROOT/artifacts/c-compiler
OUT=$WORK/files
rm -rf "$OUT"
mkdir -p "$OUT" "$WORK/brew"

# file, checksum, address, options of curl
get() {
    file=$1 sum=$2 url=$3
    shift 3
    [ -f "$file" ] || curl -fsSL -o "$file" "$@" "$url"
    echo "$sum  $file" | $SUM -c - >/dev/null
}

# For machine code. The config.h in ruby/arch is that of the Linux that C sees in IL
native_headers() {
    if [ ! -f "$WORK/ruby/include/ruby.h" ]; then
        get "$WORK/ruby.tar.gz" "$RUBY_SHA256" "https://codeload.github.com/ruby/ruby/tar.gz/refs/tags/v$RUBY"
        mkdir -p "$WORK/ruby"
        tar -xzf "$WORK/ruby.tar.gz" -C "$WORK/ruby" --strip-components=1
    fi
    (
        cd "$WORK/ruby"
        [ -f configure ] || ./autogen.sh
        [ -d .ext/include ] || ./configure --with-baseruby=no --disable-install-doc --disable-yjit --disable-zjit >configure.log
    )
    mkdir -p "$OUT/ruby/native/ruby"
    cp "$(find "$WORK/ruby/.ext/include" -name config.h | head -1)" "$OUT/ruby/native/ruby/"
}

LINUX_SHA256=$(sed -n "s/^      \"$LINUX\" => \"\(.*\)\",*$/\1/p" "$SETTINGS")
get "$WORK/$LINUX.tar.gz" "$LINUX_SHA256" "https://github.com/boule-dev/c-compiler/releases/download/$VERSION/c-compiler-$VERSION-$LINUX.tar.gz"
tar -xzf "$WORK/$LINUX.tar.gz" -C "$OUT"
rm -f "$OUT"/rilica/lib*.so* # the libraries of Ubuntu, and what says where they are from
(cd "$OUT/licenses" && ls | grep -vxE 'dotnet|llvm|llvmsharp|musl' | xargs rm)

case $PLATFORM in *-darwin)

# libLLVM of NuGet needs macOS 26 and a library that only Homebrew has. Homebrew's own of the same version works from macOS 14 on and needs zstd besides
# what macOS has. These are its packages (bottles) for macOS 14
bottle() {
    token=$(curl -fsSL "https://ghcr.io/token?scope=repository:homebrew/core/$1:pull" | sed 's/.*"token":"\([^"]*\)".*/\1/')
    get "$WORK/brew/$2.tar.gz" "$3" "https://ghcr.io/v2/homebrew/core/$1/blobs/sha256:$3" -H "Authorization: Bearer $token"
    mkdir -p "$WORK/brew/$2"
    tar -xzf "$WORK/brew/$2.tar.gz" -C "$WORK/brew/$2" --strip-components=2
}
bottle llvm/22 llvm 2cc7f47d06f17cdc75ec0c5e07bc83c1f8fbad670373f9595ef0fe1111b3afab # 22.1.8
bottle zstd zstd ac2e3b3afc6ebfab7d730b3a8d269c4d733706e9b4e7c806000090b8912701fe # 1.5.7
cp -L "$WORK/brew/llvm/lib/libLLVM.dylib" "$WORK/brew/zstd/lib/libzstd.1.dylib" "$OUT/rilica/"
cp "$WORK/brew/zstd/LICENSE" "$OUT/licenses/zstd"
chmod u+w "$OUT"/rilica/*.dylib
# That of Apple throws bitcode out of archives
mkdir "$OUT/tools"
cp -L "$WORK/brew/llvm/bin/llvm-ar" "$OUT/tools/ar"
ln -s ar "$OUT/tools/ranlib"
chmod u+w "$OUT/tools/ar"
for library in "$OUT"/rilica/*.dylib "$OUT/tools/ar"; do
    name=$(basename "$library")
    [ "$name" = ar ] || install_name_tool -id "@rpath/$name" "$library" 2>/dev/null
    for needed in $(otool -L "$library" | sed -n '2,$s/^[[:space:]]*\([^ ]*\) .*/\1/p'); do
        case $needed in
            /usr/lib/* | "@rpath/$name") ;;
            */libzstd.1.dylib) install_name_tool -change "$needed" @loader_path/libzstd.1.dylib "$library" 2>/dev/null ;;
            */libLLVM.dylib) install_name_tool -change "$needed" @loader_path/../rilica/libLLVM.dylib "$library" 2>/dev/null ;;
            *) echo "$name needs $needed" >&2; exit 1 ;;
        esac
    done
    strip -x "$library" 2>/dev/null
    codesign --force --sign - "$library" # it has changed
    otool -l "$library" | grep -A3 LC_BUILD_VERSION | grep -q 'minos 14' || { echo "$name needs a newer macOS than 14" >&2; exit 1; }
done
cat >"$OUT/licenses/SOURCES" <<'END'
libLLVM.dylib and libzstd.1.dylib in the directory rilica, and ar in the directory tools (llvm-ar), are those of Homebrew for macOS 14, unchanged except for the path in which they look for each other and for
names of local symbols that were left out: https://formulae.brew.sh/formula/llvm@22 (22.1.8) and https://formulae.brew.sh/formula/zstd (1.5.7).

libzstd can be had under the BSD licence or the GPL. It is here under the BSD licence.
END
native_headers

;;
*-mingw-ucrt)

# Those of the LLVM project need nothing else. clang is in there because hardly anybody has it on Windows, and MSYS2 has one that is too new and needs 1 GB
LLVM=22.1.8
get "$WORK/llvm-$1.exe" 16e5709785fef73c854646241c4a92c5cd574318d1b33c63330dd7721903e55c "https://github.com/llvm/llvm-project/releases/download/llvmorg-$LLVM/LLVM-$LLVM-win64.exe"
7z x -y "-o$OUT/clang" "$WORK/llvm-$1.exe" bin/clang.exe bin/llvm-ar.exe bin/LLVM-C.dll lib/clang/22/include >/dev/null
mv "$OUT/clang/bin/LLVM-C.dll" "$OUT/rilica/libLLVM.dll"
mkdir "$OUT/tools"
mv "$OUT/clang/bin/llvm-ar.exe" "$OUT/tools/ar.exe"
cat >"$OUT/licenses/SOURCES" <<END
rilica/libLLVM.dll (LLVM-C.dll), tools/ar.exe (llvm-ar.exe) and what is in the directory clang are from LLVM-$LLVM-win64.exe, unchanged:
https://github.com/llvm/llvm-project/releases/tag/llvmorg-$LLVM
END
chmod -R u=rwX,go=rX "$OUT"
find "$OUT" -type f -exec chmod 644 {} + # each version of 7z sets others, and Windows has none

;;
*-linux-musl)

# libLLVM of NuGet is for glibc. As in the archive for glibc, libstdc++ and libgcc_s stay out, and the system has to have them, which .NET needs as well
. /etc/os-release
[ "$ID" = alpine ] && [ "${VERSION_ID%.*}" = 3.24 ] || { echo "this is not Alpine Linux 3.24" >&2; exit 1; }
cp -L /usr/lib/libLLVM.so.22.1 "$OUT/rilica/libLLVM.so"
echo "Packages of Alpine Linux ${VERSION_ID%.*} that the libraries in the directory rilica come from, unchanged except for the path in which they look for each other:" >"$OUT/licenses/SOURCES"
source_of() { # name in the archive, file
    package=$(apk info -W "$2" | sed 's/.* //') # such as zstd-libs-1.6.0-r1
    origin=$(apk list -I "${package%-*-r*}" 2>/dev/null | sed -n 's/.*{\(.*\)} (.*/\1/p')
    repository=$(apk policy "${package%-*-r*}" | sed -n 's/.*\/v[0-9.]*\/\([a-z]*\)$/\1/p' | head -1)
    echo "$1: $package, https://gitlab.alpinelinux.org/alpine/aports/-/tree/${VERSION_ID%.*}-stable/$repository/$origin" >>"$OUT/licenses/SOURCES"
}
source_of libLLVM.so "$(realpath /usr/lib/libLLVM.so.22.1)"
license() { # name, address without the version, version with what is before it, file
    curl -fsSL "https://raw.githubusercontent.com/$2/$3/$4" >>"$OUT/licenses/$1"
}
for library in $(ldd "$OUT/rilica/libLLVM.so" | sed -n 's/.*=> \(\/[^ ]*\).*/\1/p' | sort -u); do
    file=$(basename "$library")
    case $file in ld-musl-* | libstdc++.so* | libgcc_s.so*) continue ;; esac
    cp -L "$library" "$OUT/rilica/"
    source_of "$file" "$(realpath "$library")"
    version=${package%-r*} version=${version##*-}
    case $file in
        libffi.so*) license libffi libffi/libffi "v$version" LICENSE ;;
        libz.so*) license zlib madler/zlib "v$version" LICENSE ;;
        libzstd.so*) license zstd facebook/zstd "v$version" LICENSE ;;
        libxml2.so*) license libxml2 GNOME/libxml2 "v$version" Copyright ;;
        liblzma.so*) license liblzma tukaani-project/xz "v$version" COPYING; license liblzma tukaani-project/xz "v$version" COPYING.0BSD ;;
        *) echo "the licence of $file is missing" >&2; exit 1 ;;
    esac
done
cat >>"$OUT/licenses/SOURCES" <<'END'

libzstd can be had under the BSD licence or the GPL. It is here under the BSD licence.
END
chmod u+w "$OUT"/rilica/lib*.so*
for library in "$OUT"/rilica/lib*.so*; do
    patchelf --set-rpath '$ORIGIN' "$library"
done
native_headers

;;
esac

# .NET looks there for the name of the file
LLVM_FILE=$(basename "$OUT"/rilica/libLLVM.*)
sed "s/libLLVM\.so/$LLVM_FILE/" "$OUT/rilica/rilica.deps.json" >"$WORK/deps.json"
cat "$WORK/deps.json" >"$OUT/rilica/rilica.deps.json"

ARCHIVE=$WORK/c-compiler-$VERSION-$PLATFORM.tar.gz
TZ=UTC find "$OUT" -exec touch -h -t 197001010000 {} +
if [ "$(uname -s)" = Darwin ]; then
    OWNER="--no-xattrs --uid 0 --gid 0"
else
    OWNER="--owner=0 --group=0 --numeric-owner"
fi
(cd "$OUT" && find . | LC_ALL=C sort | COPYFILE_DISABLE=1 tar --no-recursion --format ustar $OWNER -cf "$WORK/archive.tar" -T -)
gzip -9n <"$WORK/archive.tar" >"$ARCHIVE" # not in one line, which would hide an error of tar
ls -l "$ARCHIVE"
$SUM "$ARCHIVE"
