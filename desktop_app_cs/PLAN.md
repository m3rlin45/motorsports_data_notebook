# Inferno Analyzer v3 — C# desktop rebuild

Build a native analysis app for repeated use on new telemetry. Keep the
Python kernels as the numerical reference. The [original plan and
implementation record](https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/desktop_app_cs/PLAN.md#L1-L364) covers alternatives and measurements.

## Owner decisions

Use open-source libraries, native ScottPlot 5 charts and a replaceable
visualization layer. Use .NET 11 (#267, SDK in `global.json`) with
Avalonia 12. x64 requires x86-64-v2. Keep the tire calculator migration
independent. Draw the split-times table and gate editor ourselves.
The first release includes a delta trace, custom sectors and a YAML
track store. Defer embedded JupyterLite, CSnakes, Roslyn UDFs and SQL.

## Status by phase

### 0. Chart spike complete

The owner accepted ScottPlot for appearance, hover and navigation.
Keep semantic specs and `IChartSurface` in `Charting/`. Keep ScottPlot
dependencies inside `Charting.ScottPlot/`. `CursorLinkGroup` links data
coordinates independently of the backend. The 25 Hz and dense 500 Hz
fixtures cover ordinary and stress cases.

### 1. Profiles and native data complete

- Link the Python package's built-in YAML and share the user
  `profiles.yaml` in XDG/APPDATA. Resolve logger and vehicle from
  metadata or the Race Studio filename. Match Python calibration and
  fallback behavior. Use NativeAOT-safe YAML and profile parity cases.
- Build Rust libxrk and libibt FFI libraries from the release tags in
  `uv.lock`. Regenerate native libraries whenever either parser changes.
  The parser exposes an opaque handle, Arrow streams by channel and lap,
  and JSON metadata. `Core/Io` imports through `LibraryImport` and
  `NativeSessionReader`. Stream status is 0 success, 1 bad index,
  2 null and 3 panic. Opening failures own their error strings.
- Import scalar values once into doubles. Preserve float16 widening and
  float32 round-trips. Interpolate only channels marked for interpolation,
  otherwise forward-fill. Keep IBT time-subsamples at native rate and
  exclude per-tick vector variables from scalar series.
- Exercise Fuji XRK and libibt's `test.ibt` against Python channel data,
  metadata and lap processing. Point `INFERNO_IBT_SAMPLE` at the external
  IBT file. CI uses the parser source checkout.

### 2. Analysis kernels complete

`Core/Analysis` covers numerics, corners, zones, suspension, roll gradient,
driver analysis and tire grip. For each changed Python kernel, update
its C# port and run `just cs-kernel-fixture MODULE` in the same change.
Follow NumPy operation order before adjusting tolerances. Fit smoothing
and derivatives on full laps before selecting windows. Reports, session
coaching, the tire model and ETL are outside this desktop port.

### 3. Views and interaction

The MVVM shell, comparison sessions, channel controls, profile saving,
track store and all six views are implemented. Keep compiled bindings
and UI-thread headless tests. The shell debounces analysis, cancels
superseded work and retains hidden tabs. `analyzer_settings.json` stores
view state and selected channels per vehicle beside `profiles.yaml`.

| View | Implemented behavior |
|---|---|
| Time/Distance | Reorderable strips, fastest-lap delta, linked cursor, focus bands and uncropped traces |
| Suspension | Four velocity histograms, validated motion ratios, statistics and symmetry |
| Roll Gradient | Linked map and scatter highlights, fit lines, shared suspension ratios |
| Driver Consistency | Corner summary, detail overlay and linked track map |
| Tire Grip | Pressure or temperature, bucket percentiles, A/B comparison |
| Sectors | Gate creation and editing, undo, dirty checks, keyboard navigation and split TSV |

Keep per-scope lap selections. Region filters use snapshots of computed
windows, including in image captions. Driver matches corners by apex.
Time/Distance shades the reference lap's regions and changes the initial
view. Sectors defines the regions and stays independent. Keep user
`tracks.yaml` beside profiles. Store ordered GPS chords and interpolate
crossing times. Profile saving gives shared keys to the first tab and
retains calibration only while entered ratios still derive from it.

See the [views and UI review](https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/desktop_app_cs/PLAN.md#L291-L364) for input, theme and
accessibility decisions. A render callback may run on the Windows
compositor thread. Post limit updates to the UI thread before changing
plots or invalidating the cursor overlay. Keep the threading regression
test. Pending review items include sidebar map hover from Roll Gradient
and Sectors, Windows Segoe UI, Mica and title-bar menu spacing and the
placeholder icon. Delta against sector gates is outside the current plan.

### 4. Packaging and remaining work

CI runs NativeAOT tests on Linux and Windows before publishing. Link
parser static libraries directly. With `InfernoSelfExtract=true` embed
SkiaSharp, HarfBuzzSharp and Windows ANGLE and verify the per-user cache
by hash at startup. Keep parser DLLs separate for the trimmed Windows
preview. Check output with `tools/check_publish.py` and launch the
Windows build on a sample session.

Published releases from 1.3.1 attach `InfernoAnalyzer-CS.exe` and
`InfernoAnalyzer-CS-Linux` alongside Python artifacts. Packaging polish,
a release README and retiring the CustomTkinter app at parity remain
in the plan.

## Developer workflow

```bash
just cs-build            # dotnet build
just cs-test             # unit + headless render tests (PNGs in Tests/bin/.../renders/)
just cs-run              # launch the app (WSLg / X11 / Windows)
just cs-run FILE         # ... loading a session (.xrk/.xrz/.ibt) as Session A, or a fixture JSON as the Time/Distance demo
just cs-fixture          # regenerate App/fixtures/laps.json (laps 14 & 12 + neighbours, 25 Hz)
just cs-fixture-dense    # 13 top laps on the 500 Hz shock-pot timebase (git-ignored)
just cs-profiles-fixture # regenerate Tests/Fixtures/profiles.json from the Python profiles module
just cs-session-fixture  # regenerate Tests/Fixtures/session_86.json (Rust backend)
just cs-native           # build the libxrk/libibt FFI libraries into native/runtimes/<rid>/native/
just cs-test-aot         # the tests compiled with NativeAOT and run natively (linux-x64)
just cs-publish-win      # trimmed single-file win-x64 exe (cross-compiled, for a quick look; CI builds the NativeAOT one)
just cs-publish-linux    # linux-x64 NativeAOT binary, parsers linked in
```

