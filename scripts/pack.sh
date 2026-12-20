#!/usr/bin/env bash
# Packs the web phone, then builds the demo app from those packages alone, as another app would.
#   scripts/pack.sh <version> <new output folder>
set -euo pipefail
version=$1
mkdir -p "$(dirname "$2")"; mkdir "$2"   # Must be new, so that no other package is published with these.
out=$(cd "$2" && pwd)
root=$(cd "$(dirname "$0")/.." && pwd)
work=$(mktemp -d)

for name in Pondhawk.Phone Pondhawk.Phone.WebRtc Pondhawk.Phone.Blazor; do
  dotnet pack "$root/src/$name" -c Release -p:Version="$version" -o "$out" --nologo -v quiet
done
[ "$(ls "$out"/*.nupkg | wc -l)" = 3 ] || { echo "Expected 3 packages"; exit 1; }

# A copy outside the repository, with its own package cache, cannot find the projects by accident.
cp -r "$root/samples/Pondhawk.Phone.Demo" "$work/demo"
rm -r "$work/demo/bin" "$work/demo/obj" 2>/dev/null || true
cp "$root/Directory.Build.props" "$root/Directory.Packages.props" "$root/global.json" "$work/"
sed -i -E "s|<ProjectReference Include=\".*/(Pondhawk\.Phone[A-Za-z.]*)\.csproj\" />|<PackageReference Include=\"\1\" VersionOverride=\"$version\" />|" "$work/demo/Pondhawk.Phone.Demo.csproj"
if grep -q ProjectReference "$work/demo/Pondhawk.Phone.Demo.csproj"; then echo "The demo still refers to projects"; exit 1; fi
cat > "$work/NuGet.config" <<XML
<configuration>
  <packageSources><clear /><add key="nuget.org" value="https://api.nuget.org/v3/index.json" /><add key="packed" value="$out" /></packageSources>
  <packageSourceMapping>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
    <packageSource key="packed"><package pattern="Pondhawk.Phone" /><package pattern="Pondhawk.Phone.*" /></packageSource>
  </packageSourceMapping>
</configuration>
XML
(cd "$work/demo" && NUGET_PACKAGES="$work/cache" dotnet publish -c Release --nologo -v quiet)
for file in index.html _content/Pondhawk.Phone.Blazor/phone.js _content/Pondhawk.Phone.Blazor/phone.css _content/Pondhawk.Phone.WebRtc/dist/phone.js; do
  [ -s "$work/demo/bin/Release/net10.0/publish/wwwroot/$file" ] || { echo "Missing from the app: $file"; exit 1; }
done
echo "Packed $version. The demo app builds from the packages: $work/demo"
