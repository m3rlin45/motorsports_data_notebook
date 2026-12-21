# Inferno Analyzer

Launch `InfernoAnalyzer.exe` on Windows 10/11 or `InfernoAnalyzer` on
Linux with X11, Wayland or WSLg. Prebuilt executables include Python.

## Analyze a session

Drop an XRK/XRZ into Session A or browse to the file. Select laps and
a tab. Add Session B and select its laps for comparison. Use Maximize
for a larger chart. The configuration panel follows the active tab.

- **Suspension** shows four shock velocity histograms and bump/rebound
  statistics. Check the pot channels and motion ratios.
- **Roll Gradient** uses the same ratios, track widths in mm and lateral
  g to estimate front and rear roll in degrees per g and their ratio.
  Hover over the GPS map to highlight corresponding scatter points.
- **Driver Consistency** compares braking and throttle acceptance at
  GPS-derived corners. Set corner and throttle thresholds and sustain
  time. Switch among summary, detail and map.
- **Tire Grip** compares grip against pressure or temperature.

## Profiles

Save Profile remembers channel mappings and ratios by logger and
vehicle. Shared SW4 loggers use XRK `Vehicle` or the vehicle token in
`CMD_<Vehicle>_<Track>_…` when metadata is empty, then the logger default.

Wheel velocity equals pot velocity divided by the pot/wheel ratio,
which is `1 / wheel_per_sensor`. Preserve the per-axle `shock_calibration`
with `wheel_per_sensor`, `damper_per_sensor`, optional R² and raw points.
Use separately fitted `damper_per_wheel` for spring and damper rates.
Fit new tables with `scripts/fit_shock_calibration.py`.

## Run or build

From `desktop_app/` with Python 3.12 or 3.13 and uv installed, run
`uv sync` then `uv run python -m inferno_analyzer`. On Windows, Python
is available via `winget install Python.Python.3.12`. Linux requires Tk
(`python3-tk` on Debian/Ubuntu, `python3-tkinter` on Fedora, `tk` on Arch).

Build natively into `dist/` with the packaged PyInstaller configuration.

~~~sh
uv sync --extra build
uv run --extra build pyinstaller --clean --noconfirm inferno_analyzer.spec
~~~

### Windows build from Linux or WSL

Install Wine with 32-bit support, Xvfb and wget. Choose the commands
for your distribution.

```bash
# Ubuntu/Debian - enable 32-bit architecture first
sudo dpkg --add-architecture i386
sudo apt update
sudo apt install wine64 wine32:i386 xvfb wget

# Fedora
sudo dnf install wine xorg-x11-server-Xvfb wget

# Arch
sudo pacman -S wine xorg-server-xvfb wget
```

Run `./build_wine.sh` from `desktop_app/`. The first build installs
Python under Wine. From WSL, launch the result on Windows with

```bash
powershell.exe -Command "Start-Process '$(wslpath -w dist/InfernoAnalyzer.exe)'"
```

For Wine subprocess errors check Xvfb and 32-bit support. For missing
imports check the spec's hidden imports and collected packages. Check
Windows display scaling for blurry charts and use Alt+Tab if the
statistics window opens behind the main one. See [build history](https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/desktop_app/README.md#L40-L156)
and [analysis performance](progress.md).
