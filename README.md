# Inferno Racing Notebook Analysis

[Open the analysis tool](https://analysis-preview.inferno.racing/) and
load an AiM `.xrk` or `.xrz` file. Start with Basics for lap times,
driver inputs and GPS maps. Tire Analysis shows temperatures by corner.
Track Analysis detects turns, braking and acceleration zones.
Consistency Analysis compares braking points, speed and throttle by lap.

[JupyterLite](https://jupyterlite.readthedocs.io/) runs Python locally
with [Pyodide](https://pyodide.org/). Files and calculations stay in
your browser. IndexedDB preserves work between visits. If notebooks
fail to load, back up your work before using **Help → Clear Browser
Data** and refreshing. Clearing storage removes local changes.

[Open the tire pressure calculator](https://tires.inferno.racing/)
for manual cold pressures or per-corner predictions by circuit, car,
compound, condition and pace.

## Local development

Install Python 3.12+, [uv](https://docs.astral.sh/uv/getting-started/installation/)
and [just](https://github.com/casey/just#installation). Use `just run`
for an existing workspace. **`just run-clean` replaces the contents
of `workspace/` with template files.**

~~~sh
uv sync --extra app --group dev
just run-clean
~~~

Run `just check` for tests and source and notebook checks. Individual targets include
`lint`, `typecheck`, `lint-notebooks` and `typecheck-notebooks`.
Use `just format` and `just format-notebooks` to format.

For a local JupyterLite build and preview run

~~~sh
uv sync --extra app --extra jupyterlite
just build-and-serve-lite
~~~

The build packages this project's pure-Python wheel. PyPI supplies the
Pyodide wheels for libxrk and libibt. Update parser dependencies in
`pyproject.toml` and `uv.lock` and rebuild with `just cs-native`.

See [LICENSE](LICENSE).
