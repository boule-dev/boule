#!/bin/sh
# On Ubuntu 24.04, makes the archive that Boule downloads when a gem with C files is installed for the first time: Rilica with libLLVM, the C library musl as bitcode, and
# the headers of CRuby. It is for the kind of machine that it runs on. Nothing is published.
#
#   eng/build-c-compiler.sh          needs git, dotnet, clang, patchelf, binutils, autoconf, a C compiler, and libz3-4 for libLLVM
#
# libLLVM needs the libraries of that Ubuntu; later ones have another libxml2. They go into the archive, and
# with them the need for glibc 2.38: GLIBC in c_compiler.rb. libstdc++ and libgcc_s stay out, so that nothing in there is under the GPL. So the system has
# to have them, and new enough: STDCXX in c_compiler.rb.
#
# After a change here, raise VERSION in src/Boule.StandardLibrary/lib/boule/c_compiler.rb, publish the archive as the release VERSION of https://github.com/boule-dev/c-compiler and put
# the checksum that this prints into SUMS there.
#
# Before another RILICA: "Rilica's two assemblies" in docs/architecture.md. Extensions that people have installed go on running with the new ones.
set -eu
RILICA=721d4cd31bda572940dfb65b01f5168e8d4d4ec4
RUBY=4.0.10
RUBY_SHA256=a11470ef967d8c026ff7e50dc834cacd8da86d142081bc341f2b7250ff665c22
ROOT=$(cd "$(dirname "$0")/.." && pwd)
WORK=$ROOT/artifacts/c-compiler
VERSION=$(sed -n 's/^    VERSION = "\(.*\)"$/\1/p' "$ROOT/src/Boule.StandardLibrary/lib/boule/c_compiler.rb")
case $(uname -s)-$(uname -m) in
    Linux-x86_64) RID=linux-x64 PLATFORM=x86_64-linux ;;
    Linux-aarch64) RID=linux-arm64 PLATFORM=aarch64-linux ;;
    *) echo "not made for $(uname -s)-$(uname -m) yet" >&2; exit 1 ;;
esac
OUT=$WORK/files
mkdir -p "$WORK"
rm -rf "$OUT"
mkdir -p "$OUT/ruby"

if [ ! -d "$WORK/Rilica" ]; then
    git clone -q https://github.com/mayuki/Rilica "$WORK/Rilica"
fi
git -C "$WORK/Rilica" -c advice.detachedHead=false checkout -q $RILICA
dotnet publish "$WORK/Rilica/src/Rilica.Cli" -c Release -r $RID --self-contained false -o "$OUT/rilica" -p:DebugType=none -p:SatelliteResourceLanguages=en
rm -f "$OUT/rilica/libLLVMSharp.so" "$OUT/rilica/rilica" # not used
# Bitcode has the name of its source file as clang got it, so clang gets it without the directories of this machine
cat >"$WORK/clang" <<'END'
#!/bin/sh
for last; do :; done
case $last in
    /*.c)
        cd "$(dirname "$last")"
        for argument; do
            shift
            [ "$argument" = "$last" ] || set -- "$@" "$argument"
        done
        exec clang "$@" "$(basename "$last")"
        ;;
esac
exec clang "$@"
END
chmod +x "$WORK/clang"
RILICA_CLANG=$WORK/clang sh "$WORK/Rilica/eng/musl/build.sh"
cp -R "$WORK/Rilica/artifacts/musl-sysroot/aarch64" "$OUT/musl"
cp "$WORK/Rilica/LICENSE" "$OUT/rilica/"
mkdir "$OUT/licenses"
DEBIAN=${BOULE_DEB_ROOT:-}/usr/share # for libraries that were unpacked somewhere else
curl -fsSL -o "$OUT/licenses/musl" https://raw.githubusercontent.com/kraj/musl/v1.2.5/COPYRIGHT
PACKAGES=${NUGET_PACKAGES:-$HOME/.nuget/packages}
cp "$PACKAGES"/libllvm/*/LICENSE.TXT "$OUT/licenses/llvm"
cp "$PACKAGES"/libllvmsharp/*/LICENSE.md "$OUT/licenses/llvmsharp"
curl -fsSL -o "$OUT/licenses/dotnet" https://raw.githubusercontent.com/dotnet/runtime/v10.0.0/LICENSE.TXT # Microsoft.Extensions, System.CommandLine

# libLLVM needs libraries that not every system has, or has in this version. What belongs to the C library itself or to GCC stays out
for library in $(ldd "$OUT/rilica/libLLVM.so" | sed -n 's/.*=> \(\/[^ ]*\).*/\1/p'); do
    case $(basename "$library") in
        libc.so* | libm.so* | libdl.so* | libpthread.so* | librt.so* | ld-linux* | libstdc++.so* | libgcc_s.so*) ;;
        *)
            cp -L "$library" "$OUT/rilica/"
            package=$(dpkg -S "$(realpath "$library")" "$library" 2>/dev/null | head -1 | cut -d: -f1)
            cp -L "$DEBIAN/doc/$package/copyright" "$OUT/licenses/$package"
            echo "$(basename "$library"): $(gzip -dc "$DEBIAN/doc/$package/changelog.Debian.gz" | sed -n '1s/^\([^ ]*\) (\([^)]*\)).*/\1 \2, https:\/\/launchpad.net\/ubuntu\/+source\/\1\/\2/p')" >>"$OUT/licenses/SOURCES"
            ;;
    esac
done
if grep -v "launchpad.net" "$OUT/licenses/SOURCES"; then
    echo "a source is missing" >&2
    exit 1
fi
sed -i '1i Source packages of Ubuntu that the libraries in the directory rilica come from, unchanged except for the path in which they look for each other:' "$OUT/licenses/SOURCES"
cat >>"$OUT/licenses/SOURCES" <<'END'

libzstd can be had under the BSD licence or the GPL. It is here under the BSD licence.
The files of the other libraries mention the GPL and the LGPL, too, but only for parts of the source packages that are not here: scripts, tests, command line
tools and the packaging for Debian.
END
if ldd "$OUT/rilica/libLLVM.so" | grep "not found"; then
    exit 1
fi
chmod u+w "$OUT"/rilica/lib*.so*
for library in "$OUT"/rilica/lib*.so*; do
    patchelf --set-rpath '$ORIGIN' "$library"
done
STDCXX=$(sed -n 's/^    STDCXX = "\([^"]*\)".*/\1/p' "$ROOT/src/Boule.StandardLibrary/lib/boule/c_compiler.rb")
NEEDED=$(readelf -VW "$OUT"/rilica/lib*.so* | grep -o 'GLIBCXX_[0-9.]*' | sort -uV | tail -1)
if [ "$NEEDED" != "GLIBCXX_$STDCXX" ] || ls "$OUT"/rilica/libstdc++* "$OUT"/rilica/libgcc_s* 2>/dev/null; then
    echo "$NEEDED is needed, and c_compiler.rb has $STDCXX, or a library of GCC is in the archive" >&2
    exit 1
fi

# The headers of Ruby. config.h comes from its configure. It describes this 64-bit Linux, which is near enough to the one that extensions see
if [ ! -f "$WORK/ruby/include/ruby.h" ]; then
    [ -f "$WORK/ruby.tar.gz" ] || curl -fsSL -o "$WORK/ruby.tar.gz" "https://codeload.github.com/ruby/ruby/tar.gz/refs/tags/v$RUBY"
    echo "$RUBY_SHA256  $WORK/ruby.tar.gz" | sha256sum -c - >/dev/null
    mkdir -p "$WORK/ruby"
    tar -xzf "$WORK/ruby.tar.gz" -C "$WORK/ruby" --strip-components=1
fi
(
    cd "$WORK/ruby"
    [ -f configure ] || ./autogen.sh
    [ -d .ext/include ] || ./configure --with-baseruby=no --disable-install-doc --disable-yjit --disable-zjit >configure.log
)
cp -R "$WORK/ruby/include/." "$OUT/ruby/"
mkdir -p "$OUT/ruby/arch/ruby"
cp "$(find "$WORK/ruby/.ext/include" -name config.h | head -1)" "$OUT/ruby/arch/ruby/"
cp "$WORK/ruby/COPYING" "$WORK/ruby/BSDL" "$OUT/ruby/"

ARCHIVE=$WORK/c-compiler-$VERSION-$PLATFORM.tar.gz
tar -C "$OUT" --sort=name --owner=0 --group=0 --numeric-owner --mtime=@0 -cf - . | gzip -9n >"$ARCHIVE"
ls -l "$ARCHIVE"
sha256sum "$ARCHIVE"
