#!/bin/sh
# Copies the parts of Ruby's standard library that Boule uses unchanged and that are in no gem into src/Boule.StandardLibrary/cruby. The
# build gets the others from the gems in eng/gems/gems.json. Run it after changing the version or the list, and commit the result. The
# version must be the RUBY_VERSION of Boule.
set -eu
VERSION=4.0.10
SHA256=a11470ef967d8c026ff7e50dc834cacd8da86d142081bc341f2b7250ff665c22
FILES="
lib/bundled_gems.rb
lib/cgi.rb
lib/cgi/escape.rb
lib/cgi/util.rb
lib/pathname.rb
lib/random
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
cp "$WORK/ext/socket/lib/socket.rb" "$TO/socket.rb"
cp "$WORK/ext/pty/lib/expect.rb" "$TO/expect.rb"
cp -R "$WORK/ext/objspace/lib/." "$TO"
cp -R "$WORK/ext/win32/lib/." "$TO"
# the gem digest leaves these to the program that installs it
mkdir -p "$TO/digest/sha2"
cp "$WORK/ext/digest/lib/digest/loader.rb" "$TO/digest/loader.rb"
cp "$WORK/ext/digest/sha2/lib/sha2/loader.rb" "$TO/digest/sha2/loader.rb"
find "$TO" -type f ! -name '*.rb' -delete
echo "copied Ruby $VERSION's library to src/Boule.StandardLibrary/cruby"
# The programs of RubyGems and Bundler, for the commands `boule gem` and `boule bundle`
GEMS=$ROOT/src/Boule.StandardLibrary/rubygems
rm -rf "$GEMS/gems" "$GEMS/bin"
BUNDLER=$(sed -n 's/^ *VERSION = "\(.*\)".freeze$/\1/p' "$WORK/lib/bundler/version.rb")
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
echo "Now put the versions of the gems of Ruby $VERSION into eng/gems/gems.json, then run eng/default-gems.rb with CRuby $VERSION, which writes $GEMS/specifications/default"
