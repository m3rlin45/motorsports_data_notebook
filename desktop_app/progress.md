# Driver consistency performance

On the original nine-corner, fourteen-lap case, extracting arrays once
per lap reduced `filter_by_lap` from about 140 calls to 15. The output
stayed at 118 throttle acceptances and 126 traces.

## Summary

| Step | Avg Time | Speedup | Status |
|------|----------|---------|--------|
| Baseline | 2.132s | 1.0x | — |
| Step 1: Lap-first iteration | 0.804s | 2.65x | Kept |
| Step 2: Pre-group stats | 0.815s | — | Skipped |
| Step 3: Numpy arrays | 0.814s | — | Kept (enables Step 4) |
| Step 4: Inline TA | 0.660s | 3.23x | Kept |
| Step 5: 2D vectorized | 0.668s | — | Skipped |
| Phase 2: Array-based APIs | 0.248s | 8.60x | Kept |

The final implementation shares cached arrays across zone detection,
segment stats and throttle acceptance. The LogFile APIs wrap the array
functions. See [profiling and skipped trials](https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/desktop_app/progress.md#L1-L68).
