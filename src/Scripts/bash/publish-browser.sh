#!/usr/bin/env bash
# Builds the browser client (Client.Avalonia.Browser, WebAssembly compiled ahead of time) into
# dist/<version>/web/FlowRateClient-<version>-web.zip, with its SHA-256 beside it in a .sha256 file.
#
# Usage: ./publish-browser.sh                     the release of the version in the desktop project
#        ./publish-browser.sh --dev               a development build: <version>-dev.<UTC yyMMddHHmm>
#        ./publish-browser.sh --dev --stamp STAMP the dev build stamped STAMP (yyMMddHHmm) instead of now:
#                                                 the builds of one release share it
#
# The archive is the static site of the client, served from any folder as it is: index.html, main.js and
# _framework/, each file also compressed beside it (.br, .gz) for a server that sends those as they are.
# version.json at its root has the version of the build: a page that is open compares it with its own to
# learn that the site has a newer one. A server takes the archive by the version and checks it by the
# SHA-256 (the web stage of the Dockerfile of FlowRate-Server); anyone can serve it as well, see the wiki.
# The version is the one of the desktop project, so the browser client of a release matches its apps.
# Needs the .NET 10 SDK with the wasm-tools workload (dotnet workload install wasm-tools), and zip.
set -euo pipefail
script=$(readlink -f "$0")
cd "$(dirname "$script")/../../.."

PROJECT=src/Client/Client.Avalonia.Browser/Client.Avalonia.Browser.csproj
VERSION_PROJECT=src/Client/Client.Avalonia.Desktop/Client.Avalonia.Desktop.csproj
PUBLISH_DIR=src/Client/Client.Avalonia.Browser/bin/publish/web

dev=0
stamp=
while (( $# )); do
    case "$1" in
        --dev) dev=1 ;;
        --stamp) stamp=${2:-}; shift ;;
        --stamp=*) stamp=${1#*=} ;;
        -h|--help) sed -n '2,17p' "$script"; exit 0 ;;
        *) echo "Unknown option: $1" >&2; exit 1 ;;
    esac
    shift
done

command -v dotnet >/dev/null || { echo "error: dotnet is not installed" >&2; exit 1; }
command -v zip >/dev/null || { echo "error: zip is not installed" >&2; exit 1; }
dotnet workload list 2>/dev/null | grep -q '^wasm-tools ' ||
    { echo "error: the wasm-tools workload is missing: dotnet workload install wasm-tools" >&2; exit 1; }
if [[ -n "$stamp" ]]; then
    (( dev )) || { echo "error: --stamp is for a --dev build" >&2; exit 1; }
    [[ "$stamp" =~ ^[0-9]{10}$ ]] || { echo "error: --stamp takes yyMMddHHmm, not '$stamp'" >&2; exit 1; }
fi

base_version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$VERSION_PROJECT" | head -n1)
version=$base_version
(( dev )) && version="$version-dev.${stamp:-$(date -u +%y%m%d%H%M)}"
# Only a release goes without the mark of a dev build in the status bar
release_arguments=(-p:ReleaseBuild=true)
(( dev )) && release_arguments=()

output_dir="dist/$version/web"
archive="FlowRateClient-$version-web.zip"

echo "######## Publishing the browser client $version"
rm -rf "$PUBLISH_DIR"
dotnet publish "$PROJECT" -c Release -o "$PUBLISH_DIR" -nologo -nodeReuse:false \
    -p:Version="$base_version" "${release_arguments[@]+"${release_arguments[@]}"}"

site="$PUBLISH_DIR/wwwroot"
[[ -f "$site/index.html" && -d "$site/_framework" ]] ||
    { echo "error: the publish left no site in $site" >&2; exit 1; }
printf '{"version":"%s"}\n' "$version" > "$site/version.json"

echo "######## Packing $archive"
rm -rf "$output_dir"
mkdir -p "$output_dir"
# The .br and .gz files are stored as they are: compressing them again gains nothing
(cd "$site" && zip -qr -X -n .br:.gz "$OLDPWD/$output_dir/$archive" .)
(cd "$output_dir" && sha256sum "$archive" > "$archive.sha256")

echo "######## Done: $output_dir"
ls -l "$output_dir"
cat "$output_dir/$archive.sha256"
