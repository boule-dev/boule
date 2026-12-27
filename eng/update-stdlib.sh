#!/bin/sh
# Copies the parts of Ruby's standard library that Boule uses unchanged into src/Boule.StandardLibrary/cruby. Run it after changing the
# version or the list, and commit the result. The version must be the RUBY_VERSION of Boule.
set -eu
VERSION=4.0.10
SHA256=a11470ef967d8c026ff7e50dc834cacd8da86d142081bc341f2b7250ff665c22
FILES="
lib/English.rb
lib/cgi.rb
lib/cgi/escape.rb
lib/cgi/util.rb
lib/delegate.rb
lib/erb.rb
lib/erb
lib/fileutils.rb
lib/find.rb
lib/forwardable.rb
lib/ipaddr.rb
lib/net
lib/open-uri.rb
lib/open3.rb
lib/open3/version.rb
lib/optionparser.rb
lib/optparse.rb
lib/optparse
lib/pathname.rb
lib/pp.rb
lib/prettyprint.rb
lib/random
lib/resolv.rb
lib/rubygems/dependency.rb
lib/rubygems/deprecate.rb
lib/rubygems/errors.rb
lib/rubygems/platform.rb
lib/rubygems/requirement.rb
lib/rubygems/version.rb
lib/securerandom.rb
lib/shellwords.rb
lib/singleton.rb
lib/tempfile.rb
lib/time.rb
lib/timeout.rb
lib/tmpdir.rb
lib/tsort.rb
lib/uri.rb
lib/uri
lib/weakref.rb
lib/yaml.rb
lib/yaml
"
ROOT=$(cd "$(dirname "$0")/.." && pwd)
WORK=$ROOT/artifacts/ruby-$VERSION
TO=$ROOT/src/Boule.StandardLibrary/cruby
mkdir -p "$WORK"
[ -f "$WORK/ruby.tar.gz" ] || curl -fsSL -o "$WORK/ruby.tar.gz" "https://codeload.github.com/ruby/ruby/tar.gz/refs/tags/v$VERSION"
echo "$SHA256  $WORK/ruby.tar.gz" | sha256sum -c - >/dev/null
tar -xzf "$WORK/ruby.tar.gz" -C "$WORK" --strip-components=1
rm -rf "$TO"
for file in $FILES; do
    to=$TO/${file#lib/}
    mkdir -p "$(dirname "$to")"
    cp -R "$WORK/$file" "$to"
done
# Boule's own mkmf.rb sets the compiler and then loads this one
cp "$WORK/lib/mkmf.rb" "$TO/boule_mkmf.rb"
# Pathname is part of Ruby's core, but written in Ruby
cp "$WORK/pathname_builtin.rb" "$TO/pathname_builtin.rb"
mkdir "$TO/strscan"
cp "$WORK/ext/strscan/lib/strscan/strscan.rb" "$TO/strscan/strscan.rb"
mkdir -p "$TO/io/console"
cp "$WORK/ext/io/console/lib/console/size.rb" "$TO/io/console/size.rb"
cp "$WORK/ext/date/lib/date.rb" "$TO/date.rb"
cp "$WORK/ext/socket/lib/socket.rb" "$TO/socket.rb"
cp -R "$WORK/ext/openssl/lib/." "$TO"
cp -R "$WORK/ext/digest/lib/." "$TO"
cp -R "$WORK/ext/digest/sha2/lib/." "$TO/digest"
cp -R "$WORK/ext/psych/lib/." "$TO"
cp -R "$WORK/ext/json/lib/." "$TO"
# Copies the files of a gem that comes with Ruby. gems/bundled_gems has the version of each.
gem() {
    archive=$WORK/$1-$2.tar.gz
    [ -f "$archive" ] || curl -fsSL -o "$archive" "https://codeload.github.com/ruby/$1/tar.gz/refs/tags/v$2"
    echo "$3  $archive" | sha256sum -c - >/dev/null
    tar -xzf "$archive" -C "$TO" --strip-components=2 "$1-$2/lib"
}
gem bigdecimal 4.0.1 68a6f373c9344a306444d71cd6af98049b3d8f0645290c7fa03984319ed9834c
gem logger 1.7.0 241567861c737e02c701f5409a0390d149d8a46d25ef1f665fc0d9ff1feb8e9f
gem ostruct 0.6.3 6e8b67c721d01eedaa30ac373b580317f802a158059582df7332d91b4e27d952
gem pstore 0.2.1 f3cdb80bbd281d57997e16b3aac6c0b0db7d33275849ccb638b6fa210410c541
# Prism's own Ruby files. Part of them is generated, so the source code of Ruby does not have them. lib/prism/ffi.rb takes the place of
# the one left out. The version is that of eng/build-prism.sh.
PRISM=1.8.2
mkdir -p "$WORK/prism"
[ -f "$WORK/prism/prism.gem" ] || curl -fsSL -o "$WORK/prism/prism.gem" "https://rubygems.org/downloads/prism-$PRISM.gem"
echo "de088096c9a0e1f298edf2b2a84740ed54d56b5d60b88536f40831599d1116ef  $WORK/prism/prism.gem" | sha256sum -c - >/dev/null
tar -xf "$WORK/prism/prism.gem" -C "$WORK/prism" data.tar.gz
tar -xzf "$WORK/prism/data.tar.gz" -C "$TO" --strip-components=1 lib
rm "$TO/prism/ffi.rb"
find "$TO" -type f ! -name '*.rb' -delete
echo "copied Ruby $VERSION's library to src/Boule.StandardLibrary/cruby"
# RubyGems and Bundler as a whole, for the commands `boule gem` and `boule bundle`. The pages of bundler/man are there as .ronn, too.
GEMS=$ROOT/src/Boule.StandardLibrary/rubygems
rm -rf "$GEMS/lib" "$GEMS/gems"
mkdir -p "$GEMS/lib"
cp -R "$WORK/lib/rubygems.rb" "$WORK/lib/rubygems" "$WORK/lib/bundler.rb" "$WORK/lib/bundler" "$GEMS/lib"
find "$GEMS/lib" \( -name '*.ronn' -o -name .document \) -delete
BUNDLER=$(sed -n 's/^ *VERSION = "\(.*\)".freeze$/\1/p' "$GEMS/lib/bundler/version.rb")
mkdir -p "$GEMS/gems/bundler-$BUNDLER/exe"
# Copies a program. Its first line names Boule, and RubyGems (and Bundler) is the original one from there on.
program() {
    { echo "#!/usr/bin/env boule"; sed -n 2p "$1"; echo; echo "require \"boule/$3\""; tail -n +3 "$1"; } >"$2"
    chmod +x "$2"
}
program "$WORK/libexec/bundle" "$GEMS/gems/bundler-$BUNDLER/exe/bundle" original_bundler
program "$WORK/libexec/bundler" "$GEMS/gems/bundler-$BUNDLER/exe/bundler" original_bundler
mkdir -p "$GEMS/bin"
program "$WORK/bin/gem" "$GEMS/bin/gem" original_rubygems
for name in bundle bundler; do
    printf '#!/usr/bin/env boule\nload File.expand_path("../gems/bundler-%s/exe/%s", __dir__)\n' "$BUNDLER" $name >"$GEMS/bin/$name"
    chmod +x "$GEMS/bin/$name"
done
echo "Now run eng/default-gems.rb with CRuby $VERSION, which writes $GEMS/specifications/default"
