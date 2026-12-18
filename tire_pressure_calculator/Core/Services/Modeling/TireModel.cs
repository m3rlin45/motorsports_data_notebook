using System;
using System.Collections.Generic;
using System.Linq;

namespace TirePressureCalculator.Services.Modeling;

/// <summary>
/// In-memory wrapper around a parsed <see cref="TireModelDto"/>. Adds
/// lookup helpers that mirror the Python predictor at
/// <c>src/motorsports_data_notebook/tire_model/predict.py</c>: the entries
/// (heat, lap time, out-lap, pace curve) are the simulated rows of the exact
/// cell (track, car, condition) and nothing else (<see cref="CellRow{T}"/>,
/// #547); the fitted constants keep their condition fallback chain.
/// </summary>
public sealed class TireModel
{
    // v5 drops the per-track constant c_track (the circuit enters only
    // through its per-corner heat input q_typ_by_corner / outlap_q_by_corner).
    // Older artifacts carried K values fitted against c_track and are no
    // longer loadable.
    // v6 (#547): the entry tables hold simulated rows only; a v5 artifact's
    // logged rows are never read, so it loads too. Mirrors model.js.
    public const int SupportedSchemaVersion = 6;
    public const int MinSupportedSchemaVersion = 5;

    /// <summary>Where an entry row's numbers come from (its <c>source</c>,
    /// absent meaning logged): "sim" is a lap simulated on a committed
    /// track, whose road bank is processed from GSI's elevation tiles. A
    /// prediction reads simulated rows only (#547), so every prediction
    /// shows GSI's attribution. Mirrors predict.py.</summary>
    public const string Sim = "sim";

    /// <summary>How a simulated pace curve answers the prediction's lap
    /// time (its <c>support</c>): answered either way, flagged unless "ok".
    /// Mirrors predict.py.</summary>
    public const string PaceOk = "ok";
    public const string PaceOutsideSupport = "outside_support";
    public const string PaceNoSolution = "no_solution";

    public TireModelDto Dto { get; }

    public TireModel(TireModelDto dto)
    {
        if (dto.SchemaVersion < MinSupportedSchemaVersion || dto.SchemaVersion > SupportedSchemaVersion)
        {
            throw new InvalidOperationException(
                $"Unsupported tire_model.json schema_version {dto.SchemaVersion}; expected {MinSupportedSchemaVersion}–{SupportedSchemaVersion}. " +
                "Rebuild the artifact with `just tire-build-warmup-table`.");
        }
        Dto = dto;
    }

    /// <summary>
    /// Newest session that fed the fit, for the footer: the display-ready
    /// track-local start time ("2026-10-02 14:23 JST") when the artifact has
    /// it, else its date, else (older artifacts) the fit timestamp's date.
    /// </summary>
    public string? DataThrough =>
        !string.IsNullOrEmpty(Dto.DataThroughLocal) ? Dto.DataThroughLocal
        : Dto.DataThroughDate is { Length: >= 10 } d ? d[..10]
        : Dto.FitAtUtc is { Length: >= 10 } iso ? iso[..10]
        : null;

    /// <summary>The cars the model's constants were fitted as (FJ, Inferno 86).</summary>
    public IReadOnlyList<string> FittedCars => Dto.TauSecByCarCornerCond
        .Select(r => r.Car).Distinct().OrderBy(s => s, StringComparer.Ordinal).ToList();

    public bool IsFittedCar(string car) => FittedCars.Contains(car);

    /// <summary>The simulated heat rows, of the pooled and the raw-car
    /// table: what the pickers offer.</summary>
    private IEnumerable<G2EntryDto> SimulatedHeatRows => Dto.G2TypByTrackCarCond
        .Concat(Dto.G2TypByTrackRawCarCond ?? Array.Empty<G2EntryDto>())
        .Where(IsSim);

    /// <summary>
    /// The cars offered for selection: each car with a simulated entry (a
    /// raw car pooled under another name by its own name, #383: KK-SII,
    /// KK-F, KK-F-V2; the pooled FJ has none). Mirrors predict.py's
    /// <c>offered</c>.
    /// </summary>
    public IReadOnlyList<string> AvailableCars => SimulatedHeatRows
        .Select(r => r.Car).Distinct().OrderBy(s => s, StringComparer.Ordinal).ToList();

    /// <summary>
    /// The car to select for a saved one: kept where it is offered, else
    /// null (the caller takes the first offered car). A saved pooled "FJ"
    /// from before #383 is not offered: it has no simulated entry. Mirrors
    /// the web app's <c>selectableCar</c>.
    /// </summary>
    public string? SelectableCar(string? saved) =>
        saved is not null && AvailableCars.Contains(saved) ? saved : null;

    /// <summary>Resolve an alias-pooled car name (e.g. KK-F / KK-SII → FJ)
    /// onto the label the model was fitted with. Unknown cars pass through.</summary>
    public string ResolveCar(string car) =>
        Dto.CarAliases is { } aliases && aliases.TryGetValue(car, out var pooled) ? pooled : car;

    /// <summary>The table a car's entries are in: its own raw-car table
    /// (<paramref name="rawRows"/>, #383) for a car <c>CarAliases</c> pools
    /// under another name, else the pooled one (<paramref name="rows"/>).
    /// Mirrors predict.py's <c>entry_table</c>.</summary>
    internal IReadOnlyList<T>? EntryTable<T>(IReadOnlyList<T>? rows, IReadOnlyList<T>? rawRows, string car)
        where T : class, IEntryRow =>
        ResolveCar(car) != car ? rawRows : rows;

    private static bool IsSim(IEntryRow r) => r.Source == Sim;

    /// <summary>
    /// The simulated row of an entry table at the exact cell (track,
    /// <paramref name="car"/>, condition), in the car's own table
    /// (<see cref="EntryTable{T}"/>); null where the simulation wrote none.
    /// The one lookup of every entry (#547): no condition fallback, no
    /// average, no logged row. Mirrors predict.py's <c>cell_row</c>.
    /// </summary>
    internal T? CellRow<T>(IReadOnlyList<T>? rows, IReadOnlyList<T>? rawRows,
        string track, string car, string condition) where T : class, IEntryRow =>
        EntryTable(rows, rawRows, car)?.FirstOrDefault(
            r => r.TrackCanonical == track && r.Car == car && r.Condition == condition && IsSim(r));

    internal G2EntryDto? HeatRow(string track, string car, string condition) =>
        CellRow(Dto.G2TypByTrackCarCond, Dto.G2TypByTrackRawCarCond, track, car, condition);

    internal LapTimeEntryDto? LapTimeRow(string track, string car, string condition) =>
        CellRow(Dto.LapTimeTypByTrackCarCond, Dto.LapTimeTypByTrackRawCarCond, track, car, condition);

    internal OutlapEntryDto? OutlapRow(string track, string car, string condition) =>
        CellRow(Dto.OutlapTypByTrackCarCond, Dto.OutlapTypByTrackRawCarCond, track, car, condition);

    /// <summary>Does the simulation answer the cell: a simulated heat, lap
    /// time and out-lap row there? Mirrors predict.py's
    /// <c>has_prediction</c>.</summary>
    public bool HasPrediction(string track, string car, string condition) =>
        HeatRow(track, car, condition) is not null
        && LapTimeRow(track, car, condition) is not null
        && OutlapRow(track, car, condition) is not null;

    /// <summary>
    /// How the cell's simulated pace curve answers
    /// <paramref name="lapTimeS"/> (the target, else the typical lap time):
    /// "no_solution" under its fastest knot (answered there, the clamp),
    /// "outside_support" outside its <c>support</c> (the lap times of the
    /// car's logged range of use at the layout) or past its slowest knot,
    /// else "ok"; null for a row without a curve, or no row. Display only.
    /// Mirrors predict.py's <c>pace_status</c>.
    /// </summary>
    public string? PaceStatus(string track, string car, string condition, double lapTimeS)
    {
        if (LookupG2PaceCurve(track, car, condition) is not { } curve) return null;
        var xs = curve.LapTimeS;
        if (!(lapTimeS >= xs[0])) return PaceNoSolution;
        if (curve.Support is not { LapTimeMinS: double lo, LapTimeMaxS: double hi }
            || lapTimeS > xs[xs.Count - 1] || !(lo <= lapTimeS && lapTimeS <= hi))
            return PaceOutsideSupport;
        return PaceOk;
    }

    /// <summary>Every track with a simulated entry. Mirrors predict.py's
    /// <c>offered</c>.</summary>
    public IReadOnlyList<string> AvailableTracks => SimulatedHeatRows
        .Select(r => r.TrackCanonical).Distinct().OrderBy(s => s, StringComparer.Ordinal).ToList();

    /// <summary>The track states a prediction is asked for (predict.py's
    /// <c>TRACK_CONDITIONS</c>): dry or wet. "damp", the third state of
    /// models before 2026-12-12, is not one of them.</summary>
    public static readonly IReadOnlyList<string> TrackConditions = new[] { "dry", "wet" };

    /// <summary>True for "dry" or "wet", in any case.</summary>
    public static bool IsTrackCondition(string? condition) =>
        condition is not null && TrackConditions.Contains(condition.ToLowerInvariant());

    /// <summary>The artifact's conditions that are track states: an older
    /// artifact's "damp" is left out: no prediction is asked for it.</summary>
    public IReadOnlyList<string> AvailableConditions =>
        Dto.Conditions.Values.Where(TrackConditions.Contains).ToList();

    /// <summary>The artifact's default condition, or "dry" when it is not a
    /// track state.</summary>
    public string DefaultCondition =>
        TrackConditions.Contains(Dto.Conditions.Default) ? Dto.Conditions.Default : "dry";

    public double WRoad => Dto.EnergyBalance.WRoad;

    public double SunFactorDefault => Dto.EnergyBalance.TRoadProxy.SunFactorDefault;

    public double DeltaSunMaxC => Dto.EnergyBalance.TRoadProxy.DeltaSunMaxC;

    public double PAtmBar => Dto.GayLussac.PAtmBar;

    public double TZeroCToK => Dto.GayLussac.TZeroCToK;

    // ---- Condition fallback chain (mirrors predict.py:_CONDITION_FALLBACK) ----

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> _conditionChain =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["dry"] = new[] { "dry" },
            ["wet"] = new[] { "wet", "dry" }, // no wet data: the dry entry
        };

    internal static IReadOnlyList<string> ConditionChain(string condition) =>
        _conditionChain.TryGetValue(condition, out var chain)
            ? chain
            : new[] { condition, "dry" };

    // ---- Lookups ----

    // The constants (tau, K, compound K, corner defaults, hot-pressure
    // targets) are the fitted car's: a raw name resolves through CarAliases.
    public TauLookup LookupTau(string car, string corner, string condition)
    {
        car = ResolveCar(car);
        foreach (var cond in ConditionChain(condition))
        {
            var hit = Dto.TauSecByCarCornerCond.FirstOrDefault(
                r => r.Car == car && r.Corner == corner && r.Condition == cond);
            if (hit is not null)
            {
                return new TauLookup(hit.ValueSeconds, hit.StderrSeconds,
                    SourceBucket: $"({car}, {corner}, {cond})", FromPrior: hit.FromPrior);
            }
        }
        // (car, corner) mean across conditions
        var sameCC = Dto.TauSecByCarCornerCond.Where(r => r.Car == car && r.Corner == corner).ToList();
        if (sameCC.Count > 0)
        {
            return new TauLookup(sameCC.Average(r => r.ValueSeconds), 0.0,
                SourceBucket: $"({car}, {corner})", FromPrior: false);
        }
        // (car) mean across all corners + conditions
        var sameCar = Dto.TauSecByCarCornerCond.Where(r => r.Car == car).ToList();
        if (sameCar.Count > 0)
        {
            return new TauLookup(sameCar.Average(r => r.ValueSeconds), 0.0,
                SourceBucket: $"({car})", FromPrior: false);
        }
        return new TauLookup(Dto.PriorsWhenNoFit.TauSecSeconds, 0.0,
            SourceBucket: "(prior)", FromPrior: true);
    }

    public KLookup LookupK(string car, string corner, string condition)
    {
        car = ResolveCar(car);
        foreach (var cond in ConditionChain(condition))
        {
            var hit = Dto.KBuckets.FirstOrDefault(
                r => r.Key.Car == car && r.Key.Corner == corner && r.Key.Condition == cond);
            if (hit is not null)
            {
                return new KLookup(hit.ValueKelvinPerG2, hit.StderrKelvinPerG2, hit.NSamples,
                    SourceBucket: $"({car}, {corner}, {cond})", FromPrior: hit.FromPrior);
            }
        }
        var sameCC = Dto.KBuckets.Where(r => r.Key.Car == car && r.Key.Corner == corner).ToList();
        if (sameCC.Count > 0)
        {
            return new KLookup(sameCC.Average(r => r.ValueKelvinPerG2), 0.0,
                sameCC.Sum(r => r.NSamples),
                SourceBucket: $"({car}, {corner})", FromPrior: false);
        }
        var sameCar = Dto.KBuckets.Where(r => r.Key.Car == car).ToList();
        if (sameCar.Count > 0)
        {
            return new KLookup(sameCar.Average(r => r.ValueKelvinPerG2), 0.0,
                sameCar.Sum(r => r.NSamples),
                SourceBucket: $"({car})", FromPrior: false);
        }
        return new KLookup(Dto.PriorsWhenNoFit.KKelvinPerG2, 0.0, 0,
            SourceBucket: "(prior)", FromPrior: true);
    }

    // ---- Compound-aware K (base × compound multiplier) ----

    /// <summary>Distinct compounds fitted for a car, for UI enumeration.
    /// One tire runs on all four corners — the choice is forced, so an
    /// empty list means the car predates compound labeling.</summary>
    public IReadOnlyList<string> AvailableCompounds(string car)
    {
        car = ResolveCar(car);
        return (Dto.KByCarCompoundCornerCond ?? Array.Empty<KCompoundEntryDto>())
            .Where(r => r.Car == car).Select(r => r.Compound)
            .Distinct().OrderBy(s => s).ToList();
    }

    /// <summary>The last element of a compound K's source where the K is
    /// the car's fitted K of the condition times the compound's multiplier
    /// (<see cref="LookupCompoundK"/>). Mirrors predict.py.</summary>
    public const string CarKXMultiplier = "car_k_x_multiplier";

    /// <summary>A compound's fitted ratio to the car's base K
    /// (<c>K_compound_multipliers</c>); 1 where the artifact has none.</summary>
    public double CompoundMultiplier(string car, string compound)
    {
        car = ResolveCar(car);
        var hit = (Dto.KCompoundMultipliers ?? Array.Empty<KCompoundMultiplierDto>())
            .FirstOrDefault(r => r.Car == car && r.Compound == compound);
        return hit?.Multiplier ?? 1.0;
    }

    /// <summary>Compound-specific K, or null when the artifact has none
    /// (caller keeps the car's K). Order (predict.py
    /// <c>_lookup_compound_k</c>): the compound's own K of the condition;
    /// off the dry, the car's fitted K bucket of the condition (not a prior)
    /// times the compound's multiplier, the decomposed form K_base × m
    /// (source ending in <see cref="CarKXMultiplier"/>); then the compound's
    /// K down the rest of the condition chain (the dry).</summary>
    public KLookup? LookupCompoundK(string car, string compound, string corner, string condition)
    {
        car = ResolveCar(car);
        var rows = Dto.KByCarCompoundCornerCond ?? Array.Empty<KCompoundEntryDto>();
        var chain = ConditionChain(condition);
        foreach (var cond in chain)
        {
            var hit = rows.FirstOrDefault(
                r => r.Car == car && r.Compound == compound
                     && r.Corner == corner && r.Condition == cond);
            if (hit is not null)
            {
                return new KLookup(hit.ValueKelvinPerG2, hit.StderrKelvinPerG2, hit.NLaps,
                    SourceBucket: $"({car}, {compound}, {corner}, {cond})", FromPrior: false);
            }
            if (cond == chain[0] && cond != "dry")
            {
                var b = Dto.KBuckets.FirstOrDefault(
                    r => r.Key.Car == car && r.Key.Corner == corner
                         && r.Key.Condition == cond && !r.FromPrior);
                if (b is not null)
                {
                    return new KLookup(b.ValueKelvinPerG2 * CompoundMultiplier(car, compound),
                        b.StderrKelvinPerG2, b.NSamples,
                        SourceBucket: $"({car}, {compound}, {corner}, {cond}, {CarKXMultiplier})",
                        FromPrior: false);
                }
            }
        }
        return null;
    }

    /// <summary>Steady-state hot temp / hot pressure medians for UI
    /// prefills, via the condition chain; null when the artifact has no
    /// entry (caller keeps its static defaults).</summary>
    public CornerDefaultsLookup? LookupCornerDefaults(string car, string corner, string condition)
    {
        car = ResolveCar(car);
        var rows = Dto.CornerDefaultsByCarCornerCond ?? Array.Empty<CornerDefaultsEntryDto>();
        foreach (var cond in ConditionChain(condition))
        {
            var hit = rows.FirstOrDefault(
                r => r.Car == car && r.Corner == corner && r.Condition == cond);
            if (hit is not null)
            {
                return new CornerDefaultsLookup(hit.HotTempC, hit.HotPressureBar, hit.NLapsUsed,
                    Source: cond == condition ? "exact" : $"fallback({cond})");
            }
        }
        return null;
    }

    /// <summary>Team hot-pressure target for (car, compound) in bar gauge,
    /// or null when the artifact has none for that pair (the caller falls
    /// back to the measured median).</summary>
    public double? LookupTargetHotPressure(string car, string? compound)
    {
        if (compound is null) return null;
        car = ResolveCar(car);
        var rows = Dto.TargetHotPressureByCarCompound ?? Array.Empty<TargetHotPressureEntryDto>();
        return rows.FirstOrDefault(r => r.Car == car && r.Compound == compound)?.TargetHotPressureBar;
    }

    /// <summary>Per-corner value from a v5 map, else the entry's corner
    /// mean. A null corner (or a map without that corner) keeps the mean,
    /// so pre-v5 artifacts produce identical numbers.</summary>
    private static double PerCornerOr(
        IReadOnlyDictionary<string, double>? byCorner, string? corner, double mean) =>
        corner is not null && byCorner is not null && byCorner.TryGetValue(corner, out var v)
            ? v
            : mean;

    /// <summary>
    /// Typical flying-lap heat input of the cell's simulated row: the
    /// per-corner q_typ when <paramref name="corner"/> is given and the row
    /// carries <c>q_typ_by_corner</c>, else <c>g2_typ</c>; null without a row.
    /// </summary>
    public G2Lookup? LookupG2(string track, string car, string condition, string? corner = null) =>
        HeatRow(track, car, condition) is { } r
            ? new G2Lookup(PerCornerOr(r.QTypByCorner, corner, r.G2Typ))
            : null;

    // ---- Target-lap-time pace scaling (schema v3) ----

    /// <summary>Piecewise-linear interpolation clamped to the endpoints.
    /// Must stay in lockstep with the Python and web implementations
    /// (pinned by the parity fixture).</summary>
    internal static double InterpClamped(double x, IReadOnlyList<double> xs, IReadOnlyList<double> ys)
    {
        if (x <= xs[0]) return ys[0];
        if (x >= xs[xs.Count - 1]) return ys[ys.Count - 1];
        for (int i = 1; i < xs.Count; i++)
        {
            if (x <= xs[i])
            {
                double w = (x - xs[i - 1]) / (xs[i] - xs[i - 1]);
                return ys[i - 1] + w * (ys[i] - ys[i - 1]);
            }
        }
        return ys[ys.Count - 1];
    }

    /// <summary>The pace curve of the cell's simulated heat row; null
    /// without one.</summary>
    private G2CurveDto? LookupG2PaceCurve(string track, string car, string condition) =>
        HeatRow(track, car, condition)?.G2VsLapTime;

    /// <summary>
    /// Multiplier on the typical heat input for a target lap time; mirrors
    /// the Python predictor's <c>pace_scale</c>. Preferred: ratio along
    /// the cell's simulated-lap curve — the corner's own series when
    /// <paramref name="corner"/> is given and the curve carries
    /// <c>g2_by_corner</c>, else the corner mean (anchored at lap_time_typ
    /// so target == typical scales by exactly 1). Fallback: the physics
    /// exponent (no curve, or no row). Clamped either way.
    /// </summary>
    public G2PaceScale ComputeG2PaceScale(
        string track, string car, string condition,
        double lapTimeTypS, double targetLapTimeS, string? corner = null)
    {
        double clampMin = Dto.G2LapTimeModel?.MultiplierClamp?.Min ?? 0.4;
        double clampMax = Dto.G2LapTimeModel?.MultiplierClamp?.Max ?? 2.5;

        var curve = LookupG2PaceCurve(track, car, condition);
        if (curve is not null)
        {
            IReadOnlyList<double> series = curve.G2;
            if (corner is not null && curve.G2ByCorner is not null
                && curve.G2ByCorner.TryGetValue(corner, out var own))
                series = own;
            double reference = InterpClamped(lapTimeTypS, curve.LapTimeS, series);
            if (reference > 0)
            {
                double curveScale = InterpClamped(targetLapTimeS, curve.LapTimeS, series) / reference;
                return new G2PaceScale(
                    Math.Min(clampMax, Math.Max(clampMin, curveScale)), "curve");
            }
        }

        double exponent = Dto.G2LapTimeModel?.DefaultExponent ?? 3.0;
        double scale = Math.Pow(lapTimeTypS / targetLapTimeS, exponent);
        return new G2PaceScale(Math.Min(clampMax, Math.Max(clampMin, scale)), "exponent");
    }

    /// <summary>
    /// The cell's simulated out-lap (pit exit to the first start/finish
    /// crossing): rolling seconds and heat, integrated first from the typed
    /// pit-exit temperature; with a <paramref name="corner"/>, an
    /// <c>outlap_q_by_corner</c> entry supplies that corner's heat instead of
    /// <c>outlap_g2</c>. Null without a row.
    /// </summary>
    public OutlapLookup? LookupOutlap(string track, string car, string condition, string? corner = null) =>
        OutlapRow(track, car, condition) is { } r
            ? new OutlapLookup(r.OutlapMovingS, PerCornerOr(r.OutlapQByCorner, corner, r.OutlapG2))
            : null;

    /// <summary>The cell's simulated typical lap time (the prefill); null
    /// without a row.</summary>
    public LapTimeLookup? LookupLapTime(string track, string car, string condition) =>
        LapTimeRow(track, car, condition) is { } r ? new LapTimeLookup(r.LapTimeTypS) : null;
}

/// <summary>
/// No simulated entry answers the cell (track, car, condition): the
/// calculators make no prediction there (#547), rather than answer it from
/// logged laps. Every prediction reads the simulated rows of its exact cell
/// and nothing else; a cell the simulation does not cover (a layout with no
/// committed track, a car with no car model) is refused. Mirrors predict.py's
/// <c>NoPrediction</c>.
/// </summary>
public sealed class NoPredictionException : InvalidOperationException
{
    public string Track { get; }
    public string Car { get; }
    public string Condition { get; }

    public NoPredictionException(string track, string car, string condition)
        : base($"no prediction for {car} at {track} ({condition}): the simulation has no entry " +
               "for this cell (no committed track or no car model)")
    {
        Track = track;
        Car = car;
        Condition = condition;
    }
}

public readonly record struct OutlapLookup(double MovingSeconds, double G2);

public readonly record struct TauLookup(
    double ValueSeconds, double StderrSeconds, string SourceBucket, bool FromPrior);

public readonly record struct KLookup(
    double ValueKelvinPerG2, double StderrKelvinPerG2, int NSamples, string SourceBucket, bool FromPrior);

public readonly record struct G2Lookup(double Value);

public readonly record struct LapTimeLookup(double ValueSeconds);

public readonly record struct CornerDefaultsLookup(
    double HotTempC, double HotPressureBar, int NLapsUsed, string Source);

public readonly record struct G2PaceScale(
    double Scale, string Source);
