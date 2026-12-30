#!/bin/sh
# Builds the package Boule.Cli into artifacts/packages, with the command boule for `dotnet tool install`. Nothing is published.
# It works on this machine's platform only. `eng/pack-command.sh all` makes those to publish, one of about 100 MB for each platform, and needs eng/build-native.sh before.
# With the name of a platform, such as win-x64, it makes the one for that, to test there.
set -eu
cd "$(dirname "$0")/.."
case ${1:-} in
  '') FOR= ;;
  all) FOR=-p:AllPlatforms=true ;;
  linux-x64 | linux-arm64 | linux-musl-x64 | linux-musl-arm64 | osx-x64 | osx-arm64 | win-x64 | win-arm64) FOR=-p:PackFor=$1 ;;
  *) echo "usage: eng/pack-command.sh [all | <platform>]" >&2; exit 2 ;;
esac
if [ -n "$FOR" ] && ! ls artifacts/extensions/gems/rbs-*/lib/rbs_extension.so.dll artifacts/extensions/rilica/Rilica.Runtime.dll artifacts/extensions/rilica/Rilica.LinuxSyscalls.dll >/dev/null; then
  echo "The C extension of the gem rbs is missing, or what all extensions need. Run eng/pack.sh all first, which compiles it." >&2
  exit 1
fi
rm -f artifacts/packages/Boule.Cli.*nupkg
dotnet pack src/Boule.Cli -c Release -o artifacts/packages -p:PackCommand=true $FOR -p:ContinuousIntegrationBuild=true ${FOR:+"-warnaserror:BOULEGEMS;IRBPROFILE"}
# the package has .NET itself, and that of nix only works where its files are
if grep -qs /nix/store src/Boule.Cli/bin/Release/net11.0/*/publish/libhostfxr.*; then
  echo "This .NET SDK is from nix. Do not publish the packages: they need files in /nix/store." >&2
fi
