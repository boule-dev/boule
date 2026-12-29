#!/bin/sh
# Builds the package Boule.Cli into artifacts/packages, with the command boule for `dotnet tool install`. Nothing is published.
# It works on this machine's platform only. `eng/pack-command.sh all` makes those to publish, one of about 100 MB for each platform, and needs eng/build-native.sh before.
set -eu
cd "$(dirname "$0")/.."
case ${1:-} in
  '') ALL=false ;;
  all) ALL=true ;;
  *) echo "usage: eng/pack-command.sh [all]" >&2; exit 2 ;;
esac
rm -f artifacts/packages/Boule.Cli.*nupkg
dotnet pack src/Boule.Cli -c Release -o artifacts/packages -p:PackCommand=true -p:AllPlatforms=$ALL -p:ContinuousIntegrationBuild=true
# the package has .NET itself, and that of nix only works where its files are
if grep -qs /nix/store src/Boule.Cli/bin/Release/net11.0/*/publish/libhostfxr.*; then
  echo "This .NET SDK is from nix. Do not publish the packages: they need files in /nix/store." >&2
fi
