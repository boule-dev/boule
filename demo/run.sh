#!/bin/sh
# Runs the demo: demo/run.sh for all steps with a pause in between, demo/run.sh 3 for one.
# The first run builds Boule and installs the gems of steps 5 to 7, so it needs the network.
# With RUBY="/path/to/ruby-4.0 --yjit", steps 1, 3, 4 and 7 also run on that Ruby, to compare.
set -e
cd "$(dirname "$0")"
rid=
case $(uname -s)-$(uname -m) in
  Linux-x86_64) rid=linux-x64 ;;
  # .NET uses code compiled ahead of time only on arm64 CPUs with the LSE instructions
  Linux-aarch64) if grep -qw atomics /proc/cpuinfo; then rid=linux-arm64; fi ;;
  Darwin-arm64) rid=osx-arm64 ;;
  Darwin-x86_64) rid=osx-x64 ;;
esac
# a directory for each platform, because a container may share this one with its host
dist=artifacts/demo-${rid:-other}
mkdir -p ../artifacts
if [ -n "$rid" ]; then
  # compiled ahead of time, starts faster
  boule=../$dist/boule
  built=$boule
  build="dotnet publish src/Boule.Cli -c Release -r $rid --self-contained -o $dist"
else
  built=../src/Boule.Cli/bin/Release/net11.0/boule.dll
  boule="dotnet $built"
  build="dotnet build src/Boule.Cli -c Release"
fi

# changed <stamp> <path>...: whether a file has changed since, for example after a git pull
changed() {
  stamp=$1; shift
  [ ! -f $stamp ] || [ -n "$(find "$@" \( -name bin -o -name obj \) -prune -o -type f -newer $stamp -print | head -1)" ]
}
if [ ! -f $built ] || changed ../$dist.built ../src ../eng; then
  rm -f ../$dist.built # so that a build that was stopped starts again
  (cd .. && eng/build-prism.sh && eng/build-rbs.sh && $build)
  touch ../$dist.built
fi
# Boule compiles the C files of gems on Linux only so far
missing=
[ "$(uname -s)" = Linux ] || missing=Linux
for tool in clang make xz; do command -v $tool >/dev/null || missing="$missing $tool"; done
c_extensions=6_c_extensions
[ -z "$missing" ] || c_extensions=
for app in 5_library/Jewels $c_extensions 7_sinatra; do
  installed=../$dist.$(basename $app)
  if changed $installed $app/Gemfile $app/Gemfile.lock; then
    BUNDLE_GEMFILE=$PWD/$app/Gemfile $boule bundle install
    touch $installed
  fi
done

step() {
  case $1 in
    1) file=1_just_ruby.rb ;;
    2) file=2_dotnet.rb ;;
    3) file=3_fibers.rb ;;
    4) file=4_threads.rb ;;
    5) printf '\n== 5_library: C# calls Ruby\n'
       output=$(dotnet build 5_library/App -c Release --nologo) || { echo "$output" | grep -m1 error; exit 1; }
       dotnet run --no-build -c Release --project 5_library/App
       return ;;
    6) printf '\n== 6_c_extensions: gems written in C\n'
       if [ -n "$missing" ]; then echo "left out, it needs: $missing"; return; fi
       $boule run 6_c_extensions/app.rb
       return ;;
    7) printf '\n== 7_sinatra: a web application\n'
       # in a container, a published port only reaches a server that listens on all addresses
       if [ -z "$HOST" ] && [ -f /.dockerenv ]; then HOST=0.0.0.0; fi
       export HOST="${HOST:-localhost}"
       if [ -n "$RUBY" ]; then
         # the same application on that Ruby, with gems of its own, on the next port
         export BUNDLE_GEMFILE="$PWD/7_sinatra/Gemfile"
         gems=$(cd .. && pwd)/$dist.cruby
         BUNDLE_PATH=$gems $RUBY -e 'load Gem.bin_path("bundler", "bundle")' install
         BUNDLE_PATH=$gems PORT=4568 $RUBY 7_sinatra/app.rb &
         trap "kill $! 2>/dev/null" EXIT
         trap 'exit 130' INT TERM
       fi
       $boule run 7_sinatra/app.rb
       return ;;
    *) echo "usage: run.sh [1-7]" >&2; exit 2 ;;
  esac
  printf '\n== boule run %s\n' $file
  $boule run $file
  if [ -n "$RUBY" ] && [ "$1" != 2 ]; then
    printf '\n== ruby %s\n' $file
    $RUBY $file 2>&1 | head -40 || true
  fi
}

if [ $# -gt 0 ]; then step "$1"; exit; fi
for n in 1 2 3 4 5 6 7; do
  step $n
  [ $n = 7 ] || { printf '\n[Enter] '; read -r _ || true; }
done
