#!/bin/sh
# Builds the packages Boule and Boule.Sdk into artifacts/packages. Nothing is published.
# They work on this machine's platform only. `eng/pack.sh all` makes those to publish, for all platforms, and needs eng/build-native.sh before.
set -eu
cd "$(dirname "$0")/.."
case ${1:-} in
  '') ALL=false ;;
  all) ALL=true ;;
  *) echo "usage: eng/pack.sh [all]" >&2; exit 2 ;;
esac
# so that packages of an earlier version or for fewer platforms are not taken for new ones
rm -f artifacts/packages/Boule.[0-9]*.nupkg artifacts/packages/Boule.Sdk.*.nupkg
# first, because the packages list files of its output. ContinuousIntegrationBuild keeps this machine's paths out of the DLLs
dotnet build src/Boule.Cli -c Release -p:ContinuousIntegrationBuild=true
for package in Boule Boule.Sdk; do
  dotnet pack eng/packages/$package -c Release -o artifacts/packages -p:ContinuousIntegrationBuild=true -p:AllPlatforms=$ALL
done
