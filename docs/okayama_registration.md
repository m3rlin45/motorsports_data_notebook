# Okayama photo comparison

Okayama International Circuit's survey uses the 0.25 m orthophoto from
Okayama Infrastructure Box (iBox) in JGD2011 plane V (EPSG:6673). GSI's
seamless aerial imagery can be compared with that survey in the same
coordinate frame. The existing course, pit and elevation tables provide
the geometry; the transform applies to the GSI photo layer.

## Reproduce

Run from the repository root.

```sh
uv run --extra app --extra tire-etl --extra tire-model python -m motorsports_data_notebook.tire_model.lapsim.survey_okayama_registration --report workspace/lapsim/okayama_registration.json
```

Use `--offline` to require the raw image cache or `--cache-dir PATH` for a
different cache location. The default is the existing survey cache at
`workspace/lapsim/okayama_ibox`. The tool fetches the five iBox ortho ZIP
files `05ND9734`, `05ND9743`, `05OD0712`, `05OD0714`, `05OD0721` into
`ortho/` (about 153 MB compressed) and GSI zoom-18 imagery into
`photo/seamlessphoto/18/`. Unpacked iBox survey caches are also supported.
The five sheets cover both lanes; adjacent areas outside these sheets can
appear white in the iBox mosaic. The iBox acquisition date is unknown.
The GSI seamless layer can be replaced by its publisher over time. Retain
the source cache for this comparison. The report includes each available
original archive checksum as well as the two raster checksums. The
rasters used for the following results have these SHA-256 values.

| Raster | SHA-256 |
|---|---|
| iBox native RGB mosaic | `a3ea1e68326ae98ec4d416e6ac446c7a84059496fd555ee3538957b07976c9c4` |
| GSI matching RGB raster | `c6aaffb54b40135ed66a057f622239fd495041d0e218cd7a16459ff26cdc7d52` |

`survey_okayama_registration.load_ibox_crop()` reads the original iBox
photo and `load_gsi_crop(aligned=False)` / `load_gsi_crop(aligned=True)`
read GSI in its original and aligned placements, respectively. Both
functions take `(cache_dir, bounds)` and return an RGB array and the
actual `(west, south, east, north)` bounds. Rows run north to south. Each
accepts `resolution_m` and `offline`. The iBox default is 0.25 m and GSI's
is 0.5 m; a finer sampling grid cannot recover new image detail.

## Matches and registration

The matcher and field are shared with SUGO through `survey_registration`
and `survey_imagery`. On the existing track and pit stations, nominate
left, centre and right image windows at about 5 m intervals. Match the
0.5 m GSI raster against native 0.25 m iBox pixels in 10.5 m square
windows, subtracting background brightness at a 1.5 m scale and
approximately matching the reference blur at 0.36 m. Search ±1 m at
0.1 m steps. Keep the strongest well-constrained normalized
cross-correlation per station, with the same thresholds as SUGO and
no circuit-specific exclusions.

Swap each matched point and displacement before fitting so the
coordinates in the report are the feature locations in the iBox image,
and the reported east/north offsets go from that location to raw GSI.
Fit the same regularized Matérn-3/2 model as SUGO with a 75 m length
scale and 0.5 diagonal ridge around the mean displacement. Evaluate this
field on a 2 m grid and interpolate the field to output pixel centres;
sample the GSI raster bilinearly at those displaced coordinates.

There are 437 track matches and 60 pit matches from 2,655 candidate
windows. For each evaluation point, hold out that point and every other
match within 20 m of it in the iBox frame, including the other lane.
Compare the raw image, uniform translation, the previous Gaussian
weighted baseline and the shared Matérn field. Metrics are in metres.

| Method | 2D median | 2D P90 | 2D RMS | 2D max | Lateral median | Lateral P90 | Lateral RMS | Lateral max |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Raw GSI | 0.224 | 0.447 | 0.290 | 0.721 | 0.111 | 0.306 | 0.184 | 0.580 |
| Uniform translation | 0.173 | 0.418 | 0.258 | 0.795 | 0.092 | 0.264 | 0.146 | 0.470 |
| Gaussian baseline | 0.144 | 0.386 | 0.242 | 0.943 | 0.072 | 0.172 | 0.105 | 0.436 |
| Matérn-3/2 | 0.148 | 0.368 | 0.245 | 0.984 | 0.072 | 0.161 | 0.105 | 0.420 |

The shared Matérn field improves the 90th percentile and lateral tail
relative to the Gaussian baseline, while the Gaussian baseline has a
slightly smaller median and RMS 2D error. The worst 2D residual grows
from 0.72 m raw to 0.98 m with the selected field. In particular, the
1,500–2,000 m region has a median 2D residual of 0.37 m. Sparse or
ambiguous correspondences, paint changes and differing capture dates
can leave visible discrepancies. The field has a maximum fitted shift
of 0.56 m in the sampled matching extent and its sampled inverse
Jacobian determinant spans 0.991–1.007. The grid interpolation changes
the field at match centres by at most 0.46 mm. These are relative photo
registration measurements; absolute geodetic accuracy is unknown.

| Road station range (m) | Matches | Raw 2D median | Matérn 2D median | Matérn lateral median |
|---|---:|---:|---:|---:|
| 0–500 | 56 | 0.212 | 0.138 | 0.051 |
| 500–1,000 | 52 | 0.212 | 0.191 | 0.090 |
| 1,000–1,500 | 46 | 0.141 | 0.151 | 0.080 |
| 1,500–2,000 | 29 | 0.412 | 0.369 | 0.076 |
| 2,000–2,500 | 77 | 0.141 | 0.147 | 0.068 |
| 2,500–3,000 | 52 | 0.253 | 0.162 | 0.063 |
| 3,000–3,500 | 88 | 0.224 | 0.135 | 0.074 |
| 3,500–3,695 | 37 | 0.141 | 0.111 | 0.061 |
| Pit (all) | 60 | 0.300 | 0.139 | 0.078 |

The JSON report contains every measurement and spatial holdout prediction,
including all four statistics for each method in every listed region.
`assessment.local` identifies the Gaussian baseline, and
`assessment.matern` the shared field used for the comparison.

## Sources and attribution

- Okayama Infrastructure Box (おかやまiボックス), Okayama Prefecture (岡山県),
  orthophoto, CC BY 4.0, processed. [Dataset](https://i-box.pref.okayama.jp/datasets/251),
  [terms](https://i-box.pref.okayama.jp/pages/terms),
  [license](https://creativecommons.org/licenses/by/4.0/).
- GSI (国土地理院), seamless aerial imagery, projected and resampled for the
  comparison. [GSI tile source](https://maps.gsi.go.jp/development/ichiran.html).
- All survey-derived geometry carries the attribution in the original
  [survey guide](../data/lapsim/survey/README.md#okayama-international-circuit-okayama_gpcsv).
