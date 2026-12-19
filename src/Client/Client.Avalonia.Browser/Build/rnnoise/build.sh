#!/usr/bin/env bash
# Builds wwwroot/media/rnnoise.wasm, the noise suppression of the desktop (RNNoise) for the microphone of the
# browser, from the sources of xiph/rnnoise. The result is committed: neither CI nor a publish builds it, they
# only take it, as with the libraries of Client.LibWebRTC/Build/prebuilt.
#
# Usage: ./build.sh
# Needs curl and an Emscripten: the one of the wasm-tools workload of .NET (found in ~/.dotnet/packs or in
# $DOTNET_ROOT/packs) or any emcc on the PATH / in $EMCC.
#
# The module is standalone, without the JavaScript of Emscripten: it imports nothing and exports its memory,
# rnnoise_create / rnnoise_destroy / rnnoise_process_frame, malloc and free. The model is the one built into
# the sources (rnnoise_data.c), so rnnoise_create takes a null model. microphone-processor.js runs it on the
# audio thread, in frames of 480 samples at 48 kHz.
set -euo pipefail

# The sources, pinned: the release tarball carries the weights of the model, which the git tree downloads
RNNOISE_VERSION=0.2
RNNOISE_SHA256=90fce4b00b9ff24c08dbfe31b82ffd43bae383d85c5535676d28b0a2b11c0d37
RNNOISE_URL="https://github.com/xiph/rnnoise/releases/download/v$RNNOISE_VERSION/rnnoise-$RNNOISE_VERSION.tar.gz"

here=$(cd "$(dirname "$0")" && pwd)
output="$here/../../wwwroot/media/rnnoise.wasm"
work=${FLOWRATE_RNNOISE_DIR:-$HOME/.cache/flowrate-rnnoise}
sha256() { shasum -a 256 "$1" | cut -d' ' -f1; }

# ---- Emscripten: $EMCC, the PATH, or the packs of the .NET workload with their own Python and Node.
# Sets $emcc in this shell, not in a subshell, so the variables of the pack reach it
find_emcc() {
    if [[ -n "${EMCC:-}" ]]; then emcc=$EMCC; return; fi
    if command -v emcc >/dev/null; then emcc=$(command -v emcc); return; fi
    local packs
    for packs in "${DOTNET_ROOT:-}/packs" "$HOME/.dotnet/packs" /usr/local/share/dotnet/packs /usr/share/dotnet/packs; do
        local sdk
        sdk=$(ls -d "$packs"/Microsoft.NET.Runtime.Emscripten.*.Sdk.*/*/tools/emscripten 2>/dev/null | sort -V | tail -1 || true)
        if [[ -n "$sdk" && -x "$sdk/emcc" ]]; then
            local root=${sdk%/Microsoft.NET.Runtime.Emscripten.*}
            local version
            version=$(basename "$(dirname "$(dirname "$sdk")")")
            local suffix=${sdk#"$root"/Microsoft.NET.Runtime.Emscripten.}
            local emversion=${suffix%%.Sdk.*}
            local rid=${suffix#*.Sdk.}; rid=${rid%%/*}
            local pack="$root/Microsoft.NET.Runtime.Emscripten.$emversion"
            # What the .emscripten of the pack reads, as the wasm targets of .NET set it
            export EMSDK_PYTHON="$pack.Python.$rid/$version/tools/bin/python3"
            export DOTNET_EMSCRIPTEN_NODE_JS="$pack.Node.$rid/$version/tools/bin/node"
            export DOTNET_EMSCRIPTEN_LLVM_ROOT="$(dirname "$sdk")/bin"
            export DOTNET_EMSCRIPTEN_BINARYEN_ROOT="$(dirname "$sdk")"
            # The pack freezes its cache: the system libraries are the prebuilt ones of the Cache pack
            export EM_CACHE="$pack.Cache.$rid/$version/tools/emscripten/cache"
            emcc="$sdk/emcc"
            return
        fi
    done
    echo "No Emscripten: install the wasm-tools workload of .NET (dotnet workload install wasm-tools) or set EMCC" >&2
    exit 1
}
find_emcc

# ---- The sources
mkdir -p "$work"
tarball="$work/rnnoise-$RNNOISE_VERSION.tar.gz"
if [[ ! -f "$tarball" || $(sha256 "$tarball") != "$RNNOISE_SHA256" ]]; then
    curl -fsSL -o "$tarball" "$RNNOISE_URL"
    if [[ $(sha256 "$tarball") != "$RNNOISE_SHA256" ]]; then
        echo "The tarball of RNNoise $RNNOISE_VERSION does not have the pinned hash" >&2
        exit 1
    fi
fi
sources="$work/rnnoise-$RNNOISE_VERSION"
rm -rf "$sources"
tar -xzf "$tarball" -C "$work"

# ---- The module
src="$sources/src"
# -msimd128 lets clang vectorize the generic loops; include/ has what the tarball lacks for them
"$emcc" -O3 -msimd128 \
    -I "$sources/include" -I "$src" -I "$here/include" \
    "$src/denoise.c" "$src/rnn.c" "$src/pitch.c" "$src/kiss_fft.c" "$src/celt_lpc.c" "$src/nnet.c" \
    "$src/nnet_default.c" "$src/parse_lpcnet_weights.c" "$src/rnnoise_data.c" "$src/rnnoise_tables.c" \
    --no-entry -sSTANDALONE_WASM -sFILESYSTEM=0 \
    -sSTACK_SIZE=1MB -sINITIAL_MEMORY=8MB -sALLOW_MEMORY_GROWTH=0 \
    -sEXPORTED_FUNCTIONS=_rnnoise_create,_rnnoise_destroy,_rnnoise_process_frame,_malloc,_free \
    -o "$work/rnnoise.wasm"

cp "$work/rnnoise.wasm" "$output"
# Beside the script, committed with the module, as BUILD-INFO.txt of Client.LibWebRTC/Build/prebuilt
cp "$sources/COPYING" "$here/LICENSE.rnnoise"
cat >"$here/BUILD-INFO.txt" <<INFO
rnnoise.wasm (wwwroot/media), built by build.sh
RNNoise $RNNOISE_VERSION, $RNNOISE_URL
  tarball sha256 $RNNOISE_SHA256
Emscripten $("$emcc" --version | head -1)
rnnoise.wasm sha256 $(sha256 "$output"), $(wc -c <"$output" | tr -d ' ') bytes
INFO
echo "$output: $(wc -c <"$output" | tr -d ' ') bytes, sha256 $(sha256 "$output")"
