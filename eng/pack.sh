#!/bin/sh
# Builds the packages Boule, Boule.Sdk and Boule.Build into artifacts/packages. Nothing is published.
set -eu
cd "$(dirname "$0")/.."
# first, because the packages list files of its output
dotnet build src/Boule.Cli -c Release
dotnet pack eng/packages/Boule -c Release -o artifacts/packages
dotnet pack eng/packages/Boule.Sdk -c Release -o artifacts/packages
dotnet pack eng/packages/Boule.Build -c Release -o artifacts/packages
