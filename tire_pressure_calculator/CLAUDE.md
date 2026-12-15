# Tire Pressure Calculator

The cold tire pressure calculator; what it does and shows is in `README.md` in this folder. **Two implementations share the same behavior, strings, and settings JSON shape**, so a change to one is made in the other:

```
tire_pressure_calculator/
  Core/           # C# Avalonia shared UI + modeling (.NET 11, Avalonia 11.3)
    Services/Modeling/   # EnergyBalance, TireModel, loader — C# port of tire_model/predict.py
    Services/CircuitPredictor.cs
    ViewModels/ Views/ Localization/
  Desktop/        # Windows/Linux desktop head
  Android/        # Android head
  Tests/          # xunit tests incl. Python-parity fixture (Fixtures/python_predictions.json)
  web/            # Static web app (plain HTML/CSS/JS, no build step) — deployed to tires.inferno.racing
    js/model.js   # JS port of the modeling layer (pinned to the same parity fixture)
    js/strings.js # Must stay in sync with Core/Localization/strings.json (tested)
    js/app.js     # DOM wiring, localStorage settings (same key/shape as C# AppSettings)
    sw.js         # Service worker (installable PWA, offline); cache version stamped at deploy
    tests/        # node --test suites
```

The web app fetches `tire_model.json` at runtime; deploy workflows copy it from `data/tire_dataset/` next to `index.html`. Retraining the model (`just tire-build-warmup-table`) + redeploy is enough to update it.

## Web app

```bash
just tire-web-test    # node --test parity + unit tests
just tire-web-serve   # serve locally, open http://localhost:8080/tire_pressure_calculator/web/
```

## Building the .NET heads

```bash
# From the repository's root. Dev run (requires display - WSLg or X11):
cd tire_pressure_calculator && dotnet run --project Desktop

# Windows single-file exe (cross-compiled from Linux, trimmed, not AOT):
cd tire_pressure_calculator && \
dotnet publish Desktop/TirePressureCalculator.Desktop.csproj -c Release -r win-x64 --self-contained \
  -p:PublishAot=false -p:PublishTrimmed=true -p:TrimMode=full \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true

# Linux AOT native binary (requires clang, zlib1g-dev):
cd tire_pressure_calculator && \
dotnet publish Desktop/TirePressureCalculator.Desktop.csproj -c Release -r linux-x64 --self-contained
```

Note: Cross-OS NativeAOT is not supported. Windows builds from Linux use trimmed single-file instead. NativeAOT works for linux-x64 when building on Linux.
