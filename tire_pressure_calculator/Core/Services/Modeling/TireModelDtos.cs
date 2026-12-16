using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace TirePressureCalculator.Services.Modeling;

// DTOs mirroring data/tire_dataset/tire_model.json (schema v5). See
// docs/tire_model.md §2.7 for the schema reference. v5 has no per-track
// constant (no c_track_by_track); the informational `heat_input` block is
// not modelled — System.Text.Json ignores unknown keys.

public sealed record TireModelDto(
    [property: JsonPropertyName("schema_version")] int SchemaVersion,
    [property: JsonPropertyName("fit_at_utc")] string FitAtUtc,
    [property: JsonPropertyName("model_form")] string ModelForm,
    [property: JsonPropertyName("gay_lussac")] GayLussacConfigDto GayLussac,
    [property: JsonPropertyName("energy_balance")] EnergyBalanceConfigDto EnergyBalance,
    [property: JsonPropertyName("conditions")] ConditionsConfigDto Conditions,
    [property: JsonPropertyName("corners")] IReadOnlyList<string> Corners,
    [property: JsonPropertyName("min_samples_per_bucket")] int MinSamplesPerBucket,
    [property: JsonPropertyName("priors_when_no_fit")] PriorsDto PriorsWhenNoFit,
    [property: JsonPropertyName("tau_sec_by_car_corner_cond")] IReadOnlyList<TauEntryDto> TauSecByCarCornerCond,
    [property: JsonPropertyName("K_buckets")] IReadOnlyList<KBucketEntryDto> KBuckets,
    [property: JsonPropertyName("g2_typ_by_track_car_cond")] IReadOnlyList<G2EntryDto> G2TypByTrackCarCond,
    [property: JsonPropertyName("lap_time_typ_by_track_car_cond")] IReadOnlyList<LapTimeEntryDto> LapTimeTypByTrackCarCond,
    [property: JsonPropertyName("outlap_typ_by_track_car_cond")] IReadOnlyList<OutlapEntryDto>? OutlapTypByTrackCarCond = null,
    [property: JsonPropertyName("g2_lap_time_model")] G2LapTimeModelDto? G2LapTimeModel = null,
    [property: JsonPropertyName("K_by_car_compound_corner_cond")] IReadOnlyList<KCompoundEntryDto>? KByCarCompoundCornerCond = null,
    [property: JsonPropertyName("corner_defaults_by_car_corner_cond")] IReadOnlyList<CornerDefaultsEntryDto>? CornerDefaultsByCarCornerCond = null,
    [property: JsonPropertyName("target_hot_pressure_by_car_compound")] IReadOnlyList<TargetHotPressureEntryDto>? TargetHotPressureByCarCompound = null,
    [property: JsonPropertyName("car_aliases")] IReadOnlyDictionary<string, string>? CarAliases = null,
    [property: JsonPropertyName("data_through_date")] string? DataThroughDate = null,
    [property: JsonPropertyName("data_through_local")] string? DataThroughLocal = null,
    // The entries per raw car beside the pooled ones (#383; additive): the
    // same rows, Car the car the session names, for each raw car CarAliases
    // pools under another name. See TireModel.EntryRow.
    [property: JsonPropertyName("g2_typ_by_track_raw_car_cond")] IReadOnlyList<G2EntryDto>? G2TypByTrackRawCarCond = null,
    [property: JsonPropertyName("lap_time_typ_by_track_raw_car_cond")] IReadOnlyList<LapTimeEntryDto>? LapTimeTypByTrackRawCarCond = null,
    [property: JsonPropertyName("outlap_typ_by_track_raw_car_cond")] IReadOnlyList<OutlapEntryDto>? OutlapTypByTrackRawCarCond = null,
    // The fitted per-(car, compound) ratios to the car's base K; the
    // compound K lookup scales the car's K of a condition by them where the
    // compound has no K of that condition. See TireModel.LookupCompoundK.
    [property: JsonPropertyName("K_compound_multipliers")] IReadOnlyList<KCompoundMultiplierDto>? KCompoundMultipliers = null
);

/// <summary>What every entry row (heat, lap time, out-lap) is keyed by, and
/// where its numbers come from: <c>source</c> "sim" (a lap simulated on a
/// committed track, whose road bank is processed from GSI's elevation
/// tiles) or "logged"; absent means logged.</summary>
public interface IEntryRow
{
    string TrackCanonical { get; }
    string Car { get; }
    string Condition { get; }
    string? Source { get; }
}

// ---- Compound-aware K + UI prefill medians (schema v3 additive) ----

public sealed record KCompoundEntryDto(
    [property: JsonPropertyName("car")] string Car,
    [property: JsonPropertyName("compound")] string Compound,
    [property: JsonPropertyName("corner")] string Corner,
    [property: JsonPropertyName("condition")] string Condition,
    [property: JsonPropertyName("value_kelvin_per_g2")] double ValueKelvinPerG2,
    [property: JsonPropertyName("stderr_kelvin_per_g2")] double StderrKelvinPerG2,
    [property: JsonPropertyName("n_laps")] int NLaps
);

public sealed record KCompoundMultiplierDto(
    [property: JsonPropertyName("car")] string Car,
    [property: JsonPropertyName("compound")] string Compound,
    [property: JsonPropertyName("multiplier")] double Multiplier
);

public sealed record CornerDefaultsEntryDto(
    [property: JsonPropertyName("car")] string Car,
    [property: JsonPropertyName("corner")] string Corner,
    [property: JsonPropertyName("condition")] string Condition,
    [property: JsonPropertyName("hot_temp_c")] double HotTempC,
    [property: JsonPropertyName("hot_pressure_bar")] double HotPressureBar,
    [property: JsonPropertyName("n_laps_used")] int NLapsUsed
);

/// <summary>Team hot-pressure target per (car, compound), bar gauge
/// (data/tire_dataset/hot_pressure_targets.yaml; additive).</summary>
public sealed record TargetHotPressureEntryDto(
    [property: JsonPropertyName("car")] string Car,
    [property: JsonPropertyName("compound")] string Compound,
    [property: JsonPropertyName("target_hot_pressure_bar")] double TargetHotPressureBar
);

// ---- Target-lap-time feature (schema v3) ----

public sealed record G2LapTimeModelDto(
    [property: JsonPropertyName("method")] string? Method,
    [property: JsonPropertyName("formula")] string? Formula,
    [property: JsonPropertyName("default_exponent")] double DefaultExponent,
    [property: JsonPropertyName("multiplier_clamp")] MultiplierClampDto? MultiplierClamp
);

public sealed record MultiplierClampDto(
    [property: JsonPropertyName("min")] double Min,
    [property: JsonPropertyName("max")] double Max
);

/// <summary>Piecewise-linear heat-input vs lap-time curve: the bucket's
/// logged laps simulated at other lap times (see
/// src/motorsports_data_notebook/tire_model/pace_sim.py).</summary>
public sealed record G2CurveDto(
    [property: JsonPropertyName("lap_time_s")] IReadOnlyList<double> LapTimeS,
    [property: JsonPropertyName("g2")] IReadOnlyList<double> G2,
    [property: JsonPropertyName("n_laps")] int NLaps,
    // Simulated-lap curves: one series per corner keyed "fl"/"fr"/"rl"/"rr";
    // g2 stays as the corner mean for consumers without it.
    [property: JsonPropertyName("g2_by_corner")] Dictionary<string, double[]>? G2ByCorner = null,
    // A simulated curve's lap times of the car's logged range of use at the
    // layout: the pace status's support (TireModel.PaceStatus).
    [property: JsonPropertyName("support")] PaceSupportDto? Support = null
);

/// <summary>The lap-time range a simulated pace curve is supported over
/// (the lap of the car's highest and lowest logged use at the layout).</summary>
public sealed record PaceSupportDto(
    [property: JsonPropertyName("lap_time_min_s")] double? LapTimeMinS = null,
    [property: JsonPropertyName("lap_time_max_s")] double? LapTimeMaxS = null
);

public sealed record GayLussacConfigDto(
    [property: JsonPropertyName("p_atm_bar")] double PAtmBar,
    [property: JsonPropertyName("t_zero_c_to_k")] double TZeroCToK,
    [property: JsonPropertyName("t_cold_uses")] string TColdUses
);

public sealed record EnergyBalanceConfigDto(
    [property: JsonPropertyName("w_road")] double WRoad,
    [property: JsonPropertyName("w_road_fitted")] bool WRoadFitted,
    [property: JsonPropertyName("t_road_proxy")] TRoadProxyConfigDto TRoadProxy
);

public sealed record TRoadProxyConfigDto(
    [property: JsonPropertyName("formula")] string Formula,
    [property: JsonPropertyName("delta_sun_max_c")] double DeltaSunMaxC,
    [property: JsonPropertyName("sun_factor_default")] double SunFactorDefault
);

public sealed record ConditionsConfigDto(
    [property: JsonPropertyName("values")] IReadOnlyList<string> Values,
    [property: JsonPropertyName("default")] string Default
);

public sealed record PriorsDto(
    [property: JsonPropertyName("tau_sec_seconds")] double TauSecSeconds,
    [property: JsonPropertyName("K_kelvin_per_g2")] double KKelvinPerG2
);

public sealed record TauEntryDto(
    [property: JsonPropertyName("car")] string Car,
    [property: JsonPropertyName("corner")] string Corner,
    [property: JsonPropertyName("condition")] string Condition,
    [property: JsonPropertyName("value_seconds")] double ValueSeconds,
    [property: JsonPropertyName("stderr_seconds")] double StderrSeconds,
    [property: JsonPropertyName("n_samples_used")] int NSamplesUsed,
    [property: JsonPropertyName("from_prior")] bool FromPrior
);

public sealed record KBucketEntryDto(
    [property: JsonPropertyName("key")] KBucketKeyDto Key,
    [property: JsonPropertyName("value_kelvin_per_g2")] double ValueKelvinPerG2,
    [property: JsonPropertyName("stderr_kelvin_per_g2")] double StderrKelvinPerG2,
    [property: JsonPropertyName("n_samples")] int NSamples,
    [property: JsonPropertyName("from_prior")] bool FromPrior,
    [property: JsonPropertyName("from_single_track")] bool FromSingleTrack
);

public sealed record KBucketKeyDto(
    [property: JsonPropertyName("car")] string Car,
    [property: JsonPropertyName("corner")] string Corner,
    [property: JsonPropertyName("condition")] string Condition
);

public sealed record G2EntryDto(
    [property: JsonPropertyName("track_canonical")] string TrackCanonical,
    [property: JsonPropertyName("car")] string Car,
    [property: JsonPropertyName("condition")] string Condition,
    [property: JsonPropertyName("g2_typ")] double G2Typ,
    [property: JsonPropertyName("n_laps_used")] int NLapsUsed,
    [property: JsonPropertyName("g2_vs_lap_time")] G2CurveDto? G2VsLapTime = null,
    // Schema v5: per-corner typical heat input keyed "fl"/"fr"/"rl"/"rr".
    // g2_typ stays as the corner mean for older consumers.
    [property: JsonPropertyName("q_typ_by_corner")] Dictionary<string, double>? QTypByCorner = null,
    [property: JsonPropertyName("source")] string? Source = null
) : IEntryRow;

public sealed record OutlapEntryDto(
    [property: JsonPropertyName("track_canonical")] string TrackCanonical,
    [property: JsonPropertyName("car")] string Car,
    [property: JsonPropertyName("condition")] string Condition,
    [property: JsonPropertyName("outlap_moving_s")] double OutlapMovingS,
    [property: JsonPropertyName("outlap_g2")] double OutlapG2,
    [property: JsonPropertyName("n_laps_used")] int NLapsUsed,
    // Schema v5: per-corner out-lap heat input; outlap_g2 stays as the mean.
    [property: JsonPropertyName("outlap_q_by_corner")] Dictionary<string, double>? OutlapQByCorner = null,
    [property: JsonPropertyName("source")] string? Source = null
) : IEntryRow;

public sealed record LapTimeEntryDto(
    [property: JsonPropertyName("track_canonical")] string TrackCanonical,
    [property: JsonPropertyName("car")] string Car,
    [property: JsonPropertyName("condition")] string Condition,
    [property: JsonPropertyName("lap_time_typ_s")] double LapTimeTypS,
    [property: JsonPropertyName("n_laps_used")] int NLapsUsed,
    [property: JsonPropertyName("source")] string? Source = null
) : IEntryRow;

// Source-gen context — AOT-friendly. Single entry point lets us deserialize
// the full root DTO without runtime reflection.
[JsonSerializable(typeof(TireModelDto))]
[JsonSerializable(typeof(Dictionary<string, double>))]
public partial class TireModelJsonContext : JsonSerializerContext { }
