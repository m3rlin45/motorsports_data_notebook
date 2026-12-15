# C# Desktop Analyzer (desktop_app_cs/)

`PLAN.md` is the plan and the status of each phase; history goes there, not here.

- **Threads:** charts use `Charting.ScottPlot/UiThreadPlot`, never `AvaPlot` directly. A handler of a ScottPlot render event (`AxisLimitsChanged` and the like) posts its work (`ScottPlotStripChart.QueueLimitsChanged`); it does not change plots or invalidate controls there.
- The headless tests draw everything on the UI thread, so a threading mistake passes them unless a test looks for it, as `StripChartInteractionTests` does.
- **Exceptions:** no catch-and-continue code of our own; `CrashLog` is the one place that decides what an unhandled exception does.
- **Tests:** the test project is published NativeAOT, so no reflection-based test extensions. UI tests and tests that drive view models are plain `[Fact]`s whose body runs through `Ui.Run(...)`.
- **Kernels** match numpy's operation order (pairwise sums, `x * (π/180)`, numpy `_lerp`, float32 round-trips) before a tolerance is loosened. A kernel cuts to the region windows after any smoothing or differentiation over the whole lap.
- **Charting:** no ScottPlot type above `Charting.ScottPlot`. A spec names a colour by `ChartColors` token, never a hex literal. A backend derives from `ScottPlotSurface<TSpec>` (or `ScottPlotGridSurface<TSpec>`) and styles plots through `PlotStyle` / `MapStyle` only. Re-run the dataviz palette validator after touching the lap hues in `ChartColors`.
- **Tabs:** a number typed by the user is a `NumericFieldViewModel`, and an invalid one is a `Hint`, never a silent default. Read laps with `session.SelectedIn(Scope)`.
- **A tab that uses the ticked regions** overrides `RegionUse`, puts `RegionSnapshot()` in its parameters, passes `selection.Windows(log, laps, slot)` as the kernel's `windowsByLap`, sets `RegionLabel` in `Display` (cleared in `ClearDisplay`), shows `RegionTagView` beside its title and binds `ChartHost.Caption` to `ImageCaption`.
- **Views** use the classes and tokens in `App/Styles/AppStyles.axaml` (no inline font sizes, paddings or colours) and host charts in `ChartHost`. A new tab adds a case to `TabViewLocator` and `ConfigViewLocator` (a missing one shows no error) and lays its toolbar out in the common order: title, parameters, view switch, Channels…, Statistics.
- **PR screenshots** of a view are the headless render tests' PNGs (`Tests/bin/Debug/net11.0/renders/`, saved with `RenderSmokeTests.SaveRender`), taken at the commit that adds the view.
