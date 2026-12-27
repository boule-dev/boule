#!/bin/sh
# Runs the demo: demo/run.sh for all steps with a pause in between, demo/run.sh 3 for one.
# With RUBY="/path/to/ruby-4.0 --yjit", steps 1, 3 and 4 also run on that Ruby, to compare.
set -e
cd "$(dirname "$0")"
boule=../artifacts/dist/boule

if [ ! -x $boule ]; then
  (cd .. && eng/build-prism.sh && eng/build-rbs.sh &&
    dotnet publish src/Boule.Cli -c Release -r linux-x64 --self-contained -o artifacts/dist)
fi

step() {
  case $1 in
    1) file=1_just_ruby.rb ;;
    2) file=2_dotnet.rb ;;
    3) file=3_fibers.rb ;;
    4) file=4_threads.rb ;;
    5) printf '\n== 5_library: C# calls Ruby\n'
       built=$(dotnet build 5_library/App -c Release --nologo) || { echo "$built" | grep -m1 error; exit 1; }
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
