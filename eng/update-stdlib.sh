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
lib/find.rb
lib/forwardable.rb
lib/optionparser.rb
lib/optparse.rb
lib/optparse
lib/pathname.rb
lib/prettyprint.rb
lib/random
lib/securerandom.rb
lib/shellwords.rb
lib/singleton.rb
lib/time.rb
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
# Pathname is part of Ruby's core, but written in Ruby
cp "$WORK/pathname_builtin.rb" "$TO/pathname_builtin.rb"
mkdir "$TO/strscan"
cp "$WORK/ext/strscan/lib/strscan/strscan.rb" "$TO/strscan/strscan.rb"
cp "$WORK/ext/date/lib/date.rb" "$TO/date.rb"
cp -R "$WORK/ext/psych/lib/." "$TO"
cp -R "$WORK/ext/json/lib/." "$TO"
# bigdecimal comes with Ruby as a gem (gems/bundled_gems has the version)
BIGDECIMAL=4.0.1
BIGDECIMAL_SHA256=68a6f373c9344a306444d71cd6af98049b3d8f0645290c7fa03984319ed9834c
[ -f "$WORK/bigdecimal.tar.gz" ] || curl -fsSL -o "$WORK/bigdecimal.tar.gz" "https://codeload.github.com/ruby/bigdecimal/tar.gz/refs/tags/v$BIGDECIMAL"
echo "$BIGDECIMAL_SHA256  $WORK/bigdecimal.tar.gz" | sha256sum -c - >/dev/null
tar -xzf "$WORK/bigdecimal.tar.gz" -C "$TO" --strip-components=2 "bigdecimal-$BIGDECIMAL/lib"
find "$TO" -type f ! -name '*.rb' -delete
echo "copied Ruby $VERSION's library to src/Boule.StandardLibrary/cruby"
