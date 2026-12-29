#!/bin/sh
# Builds the packages Boule, Boule.Sdk and Boule.Templates into artifacts/packages. Nothing is published.
# They work on this machine's platform only. `eng/pack.sh all` makes those to publish, for all platforms, and needs eng/build-native.sh before.
set -eu
cd "$(dirname "$0")/.."
case ${1:-} in
  '') ALL=false ;;
  all) ALL=true ;;
  *) echo "usage: eng/pack.sh [all]" >&2; exit 2 ;;
esac
# so that packages of an earlier version or for fewer platforms are not taken for new ones
rm -f artifacts/packages/Boule.[0-9]*.nupkg artifacts/packages/Boule.Sdk.*.nupkg artifacts/packages/Boule.Templates.*.nupkg
# first, because the packages list files of its output. ContinuousIntegrationBuild keeps this machine's paths out of the DLLs
dotnet build src/Boule.Cli -c Release -p:ContinuousIntegrationBuild=true
if [ $ALL = true ] && ! ls artifacts/extensions/gems/rbs-*/lib/rbs_extension.so.dll >/dev/null; then
  echo "The C extension of the gem rbs could not be compiled, see the warning of the build. Packages to publish need it." >&2
  exit 1
fi
for package in Boule Boule.Sdk Boule.Templates; do
  dotnet pack eng/packages/$package -c Release -o artifacts/packages -p:ContinuousIntegrationBuild=true -p:AllPlatforms=$ALL
done
