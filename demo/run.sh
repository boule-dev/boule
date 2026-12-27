#!/bin/sh
# Runs the demo: demo/run.sh for all steps with a pause in between, demo/run.sh 3 for one.
# With RUBY="/path/to/ruby-4.0 --yjit", steps 1, 3 and 4 also run on that Ruby, to compare.
set -e
cd "$(dirname "$0")"
rid=
case $(uname -m) in
  x86_64) rid=linux-x64 ;;
  # .NET uses code compiled ahead of time only on arm64 CPUs with the LSE instructions
  aarch64) if grep -qw atomics /proc/cpuinfo; then rid=linux-arm64; fi ;;
esac
if [ -n "$rid" ]; then
  # compiled ahead of time, starts faster
  boule=../artifacts/dist/boule
  built=$boule
  build="dotnet publish src/Boule.Cli -c Release -r $rid --self-contained -o artifacts/dist"
else
  built=../src/Boule.Cli/bin/Release/net11.0/boule.dll
  boule="dotnet $built"
  build="dotnet build src/Boule.Cli -c Release"
fi

# build again whenever the sources have changed since, for example after a git pull
stamp=../artifacts/demo-built
if [ ! -f $stamp ] || [ ! -f $built ] || [ -n "$(find ../src ../eng \( -name bin -o -name obj \) -prune -o -type f -newer $stamp -print | head -1)" ]; then
  (cd .. && eng/build-prism.sh && eng/build-rbs.sh && $build)
  touch $stamp
fi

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
    *) echo "usage: run.sh [1-5]" >&2; exit 2 ;;
  esac
  printf '\n== boule run %s\n' $file
  $boule run $file
  if [ -n "$RUBY" ] && [ "$1" != 2 ]; then
    printf '\n== ruby %s\n' $file
    $RUBY $file 2>&1 | head -40 || true
  fi
}

if [ $# -gt 0 ]; then step "$1"; exit; fi
for n in 1 2 3 4 5; do
  step $n
  [ $n = 5 ] || { printf '\n[Enter] '; read -r _ || true; }
done
