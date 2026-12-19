# Building RNNoise for the browser

The browser client takes the noise out of the microphone and detects the voice for the voice gate with
[RNNoise](https://github.com/xiph/rnnoise), as the desktop does through `audiornnoise` of GStreamer. It runs in
the worklet of the microphone (`wwwroot/media/microphone-processor.js`), on the audio thread of the page, from
`wwwroot/media/rnnoise.wasm`.

The module is built by hand with `build.sh` and **committed**, as the libraries of
`Client.LibWebRTC/Build/prebuilt`: neither CI nor a publish builds it, they only take it. `BUILD-INFO.txt` holds
what it was built from and its SHA-256, `LICENSE.rnnoise` the license of RNNoise (BSD-3-Clause). Rebuild it when
the pinned version changes, not otherwise.

| Source | Version |
|---|---|
| RNNoise | 0.2, the release tarball (it carries the weights of the model) |
| Emscripten | the one of the `wasm-tools` workload of .NET, or any `emcc` |

```sh
./build.sh          # ~/.cache/flowrate-rnnoise holds the sources; FLOWRATE_RNNOISE_DIR moves it
```

The module is standalone: it imports nothing, exports its memory, `rnnoise_create`, `rnnoise_destroy`,
`rnnoise_process_frame`, `malloc` and `free`, and has the model built in (`rnnoise_create(0)`). Its memory is
fixed at 8 MB with a stack of 1 MB: RNNoise needs more stack than the default of Emscripten.

`include/os_support.h` stands in for the header of Opus that the generic code of RNNoise 0.2 includes and its
tarball lacks: WebAssembly takes that code, as it has neither SSE nor NEON.

It takes about 0.03 ms for a frame of 10 ms, and adds 20 ms to the microphone when it denoises: a frame of
buffering in the worklet and one inside RNNoise, as on the desktop. Without the module, or at another rate than
48 kHz, the browser keeps its own suppressor and the gate goes by the level alone.
