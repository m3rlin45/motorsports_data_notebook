using System.IO;
using System.Reflection;
using TirePressureCalculator.Services.Modeling;

namespace TirePressureCalculator.Tests;

public class TireModelTests
{
    private static TireModel LoadBundled() =>
        TireModelLoader.LoadEmbedded(typeof(TireModel).Assembly);

    // ---------- Loader / schema-version gate ----------

    [Fact]
    public void LoadEmbedded_ParsesBundledArtifact()
    {
        var model = LoadBundled();
        Assert.InRange(model.Dto.SchemaVersion,
            TireModel.MinSupportedSchemaVersion, TireModel.SupportedSchemaVersion);
        Assert.NotNull(model.Dto.FitAtUtc);
        Assert.True(model.Dto.KBuckets.Count > 0, "expected at least one K bucket");
    }

    // Minimal valid-shaped artifact JSON at a given schema_version; bypasses
    // the embedded path so the tests can feed a stream directly.
    private static string MinimalArtifactJson(int schemaVersion) => $$$"""
        {
          "schema_version": {{{schemaVersion}}},
          "fit_at_utc": "2026-01-01T00:00:00Z",
          "model_form": "old",
          "gay_lussac": {"p_atm_bar": 1.0, "t_zero_c_to_k": 273.15, "t_cold_uses": "T_air"},
          "energy_balance": {"w_road": 0.2, "w_road_fitted": false,
            "t_road_proxy": {"formula": "x", "delta_sun_max_c": 10.0, "sun_factor_default": 1.0}},
          "conditions": {"values": ["dry"], "default": "dry"},
          "corners": ["fl", "fr", "rl", "rr"],
          "min_samples_per_bucket": 5,
          "priors_when_no_fit": {"tau_sec_seconds": 240.0, "K_kelvin_per_g2": 60.0},
          "tau_sec_by_car_corner_cond": [],
          "K_buckets": [],
          "g2_typ_by_track_car_cond": [],
          "lap_time_typ_by_track_car_cond": []
        }
        """;

    private static TireModel LoadFromJson(string json)
    {
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
        return TireModelLoader.LoadFromStream(stream);
    }

    // v4 and below carried K values fitted against the per-track c_track,
    // which v5 dropped; they are no longer loadable.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(7)]
    public void Loader_RefusesUnsupportedSchemaVersion(int schemaVersion)
    {
        Assert.Throws<InvalidOperationException>(() => LoadFromJson(MinimalArtifactJson(schemaVersion)));
    }

    // v6 (#547) ships simulated entries only; a v5 artifact's logged rows
    // are never read, so both load.
    [Theory]
    [InlineData(5)]
    [InlineData(6)]
    public void Loader_AcceptsSchemaVersions5And6(int schemaVersion)
    {
        var model = LoadFromJson(MinimalArtifactJson(schemaVersion));
        Assert.Equal(schemaVersion, model.Dto.SchemaVersion);
    }

    [Fact]
    public void Loader_IgnoresLegacyCTrackKeys()
    {
        // A v5 artifact written by an older trainer may still carry the
        // c_track keys (all 1.0); they are unknown to the DTOs and ignored.
        var json = MinimalArtifactJson(5)
            .Replace("\"K_kelvin_per_g2\": 60.0}", "\"K_kelvin_per_g2\": 60.0, \"c_track\": 1.0}")
            .Replace("\"K_buckets\": [],",
                "\"K_buckets\": [],\n  \"c_track_by_track\": [{\"track_canonical\": \"synth\", \"value\": 1.0, \"stderr\": 0.0, \"n_buckets_used\": 4, \"anchor\": true}],");
        Assert.Contains("c_track_by_track", json);
        var model = LoadFromJson(json);
        Assert.Equal(60.0, model.Dto.PriorsWhenNoFit.KKelvinPerG2);
    }

    [Fact]
    public void Loader_ParsesV5PerCornerFieldsAndIgnoresHeatInputBlock()
    {
        const string json = """
            {
              "schema_version": 5,
              "fit_at_utc": "2026-01-01T00:00:00Z",
              "model_form": "v5",
              "gay_lussac": {"p_atm_bar": 1.0, "t_zero_c_to_k": 273.15, "t_cold_uses": "T_air"},
              "energy_balance": {"w_road": 0.2, "w_road_fitted": false,
                "t_road_proxy": {"formula": "x", "delta_sun_max_c": 10.0, "sun_factor_default": 1.0}},
              "conditions": {"values": ["dry"], "default": "dry"},
              "corners": ["fl", "fr", "rl", "rr"],
              "min_samples_per_bucket": 5,
              "priors_when_no_fit": {"tau_sec_seconds": 240.0, "K_kelvin_per_g2": 60.0},
              "tau_sec_by_car_corner_cond": [],
              "K_buckets": [],
              "g2_typ_by_track_car_cond": [
                {"track_canonical": "synth", "car": "Car", "condition": "dry", "g2_typ": 1.0, "n_laps_used": 10,
                 "q_typ_by_corner": {"fl": 1.3, "fr": 0.9, "rl": 1.1, "rr": 0.7}, "source": "sim"},
                {"track_canonical": "other", "car": "Car", "condition": "dry", "g2_typ": 0.8, "n_laps_used": 3,
                 "source": "sim"}
              ],
              "lap_time_typ_by_track_car_cond": [],
              "outlap_typ_by_track_car_cond": [
                {"track_canonical": "synth", "car": "Car", "condition": "dry",
                 "outlap_moving_s": 90.0, "outlap_g2": 0.4, "n_laps_used": 10,
                 "outlap_q_by_corner": {"fl": 0.6, "fr": 0.3, "rl": 0.5, "rr": 0.2}, "source": "sim"}
              ],
              "heat_input": {"form": "q = ...", "v_ref_ms": 30.0,
                "geometry_by_car": {"Car": {"wheelbase_m": 2.5}},
                "drive_by_car": {"Car": "rwd"}, "brake_by_car": {"Car": {"front_bias": 0.6}}}
            }
            """;
        var model = LoadFromJson(json);

        var entry = model.Dto.G2TypByTrackCarCond.Single(r => r.TrackCanonical == "synth");
        Assert.NotNull(entry.QTypByCorner);
        Assert.Equal(1.3, entry.QTypByCorner!["fl"]);
        Assert.Null(model.Dto.G2TypByTrackCarCond.Single(r => r.TrackCanonical == "other").QTypByCorner);

        // Corner-aware lookup resolves the per-corner value; no corner (or no
        // map) keeps the mean so pre-v5 numbers are preserved.
        Assert.Equal(1.1, model.LookupG2("synth", "Car", "dry", "rl")!.Value.Value);
        Assert.Equal(1.0, model.LookupG2("synth", "Car", "dry")!.Value.Value);
        Assert.Equal(0.8, model.LookupG2("other", "Car", "dry", "rl")!.Value.Value);
        // The cell's own row only: no wet row, no wet value (no fallback to the dry).
        Assert.Null(model.LookupG2("synth", "Car", "wet", "fr"));

        var outlap = model.LookupOutlap("synth", "Car", "dry", "rr");
        Assert.NotNull(outlap);
        Assert.Equal(0.2, outlap!.Value.G2);
        Assert.Equal(90.0, outlap.Value.MovingSeconds);
        Assert.Equal(0.4, model.LookupOutlap("synth", "Car", "dry")!.Value.G2);
    }

    [Fact]
    public void LookupG2AndOutlap_CornerArgumentIsInertWithoutPerCornerFields()
    {
        // The committed artifact may or may not carry the v5 fields; when it
        // does not, passing a corner must not change a single number.
        var model = LoadBundled();
        if (model.Dto.G2TypByTrackCarCond.Any(r => r.QTypByCorner is not null)) return;
        foreach (var track in model.AvailableTracks)
            foreach (var car in model.AvailableCars)
                foreach (var corner in new[] { "fl", "fr", "rl", "rr" })
                {
                    Assert.Equal(model.LookupG2(track, car, "dry"),
                        model.LookupG2(track, car, "dry", corner));
                    Assert.Equal(model.LookupOutlap(track, car, "dry"),
                        model.LookupOutlap(track, car, "dry", corner));
                }
    }

    // ---------- Available cars / tracks / conditions ----------

    [Fact]
    public void AvailableCars_AreTheCarsWithASimulatedEntry()
    {
        var model = LoadBundled();
        Assert.Contains("Inferno 86", model.AvailableCars);
        // the FJ's raw cars (#383), each by its own name; the pooled FJ has
        // no simulated entry of its own (#547)
        Assert.Contains("KK-SII", model.AvailableCars);
        Assert.DoesNotContain("FJ", model.AvailableCars);
        Assert.Null(model.SelectableCar("FJ"));
        Assert.Equal("KK-SII", model.SelectableCar("KK-SII"));
    }

    [Fact]
    public void ResolveCar_MapsAliasedNamesToPooledLabel()
    {
        var model = LoadBundled();
        Assert.Equal("FJ", model.ResolveCar("KK-F"));
        Assert.Equal("FJ", model.ResolveCar("KK-SII"));
        Assert.Equal("FJ", model.ResolveCar("FJ"));
        Assert.Equal("Inferno 86", model.ResolveCar("Inferno 86"));
    }

    [Fact]
    public void AvailableTracks_ListsEveryTrackWithASimulatedHeatRow()
    {
        var model = LoadBundled();
        Assert.Contains("tsukuba_2000", model.AvailableTracks);
        var simulated = model.Dto.G2TypByTrackCarCond
            .Concat(model.Dto.G2TypByTrackRawCarCond ?? Array.Empty<G2EntryDto>())
            .Where(r => r.Source == TireModel.Sim)
            .Select(r => r.TrackCanonical).Distinct().OrderBy(s => s, StringComparer.Ordinal);
        Assert.Equal(simulated, model.AvailableTracks);
    }

    [Fact]
    public void AvailableConditions_AreDryAndWet()
    {
        var model = LoadBundled();
        Assert.Equal(new[] { "dry", "wet" }, model.AvailableConditions);
        Assert.Equal("dry", model.DefaultCondition);
    }

    [Fact]
    public void AvailableConditions_LeaveOutAnOlderArtifactsDamp()
    {
        // An artifact from before 2026-12-12 lists a third state, "damp": no
        // prediction is asked for it, so it is not offered, nor its default.
        var older = new TireModel(LoadBundled().Dto with
        {
            Conditions = new ConditionsConfigDto(new[] { "dry", "damp", "wet" }, "damp"),
        });
        Assert.Equal(new[] { "dry", "wet" }, older.AvailableConditions);
        Assert.Equal("dry", older.DefaultCondition);
    }

    [Fact]
    public void GayLussac_TColdUses_MatchesPythonConvention()
    {
        // Pinning this prevents accidental schema drift: the manual calculator
        // and the predictor must agree that the Gay-Lussac cold side uses T_air.
        var model = LoadBundled();
        Assert.Equal("T_air", model.Dto.GayLussac.TColdUses);
    }

    // ---------- Condition fallback chain ----------

    [Fact]
    public void ConditionChain_Dry_ReturnsDryOnly()
    {
        Assert.Equal(new[] { "dry" }, TireModel.ConditionChain("dry"));
    }

    [Fact]
    public void ConditionChain_Wet_FallsBackToDry()
    {
        Assert.Equal(new[] { "wet", "dry" }, TireModel.ConditionChain("wet"));
    }

    // ---------- Lookup helpers ----------

    [Fact]
    public void LookupK_FJ_FL_Dry_HitsExactBucket()
    {
        var model = LoadBundled();
        var k = model.LookupK("FJ", "fl", "dry");
        Assert.False(k.FromPrior);
        Assert.Contains("FJ, fl, dry", k.SourceBucket);
        Assert.True(k.ValueKelvinPerG2 > 0);
    }

    [Fact]
    public void LookupK_FJ_Wet_ResolvesToAFittedBucketThroughTheChain()
    {
        // Rain τ/K are fitted per condition when a (car, track) rain bucket has
        // enough sessions, else the lookup walks wet → dry. Either way a
        // wet FJ lookup must land on a fitted (FJ, fl, *) bucket, never a prior.
        var model = LoadBundled();
        var k = model.LookupK("FJ", "fl", "wet");
        Assert.False(k.FromPrior);
        Assert.StartsWith("(FJ, fl,", k.SourceBucket);
    }

    [Fact]
    public void LookupK_UnknownCar_ReturnsPrior()
    {
        var model = LoadBundled();
        var k = model.LookupK("Fictional Car", "fl", "dry");
        Assert.True(k.FromPrior);
        Assert.Equal(model.Dto.PriorsWhenNoFit.KKelvinPerG2, k.ValueKelvinPerG2);
    }

    [Fact]
    public void LookupTau_FJ_FL_Dry_IsInPhysicalRange()
    {
        var model = LoadBundled();
        var tau = model.LookupTau("FJ", "fl", "dry");
        Assert.False(tau.FromPrior);
        // Plan says racing-tire τ is typically 150–350 s.
        // τ is measured from pit exit with the stint anchored on the pit-exit
        // TPMS reading (v0.26): 400–800 s on the fleet, longer than the v0
        // numbers that anchored after the out-lap.
        Assert.InRange(tau.ValueSeconds, 100.0, 900.0);
    }

    [Fact]
    public void LookupG2_Tsukuba_KKSII_Dry_IsInPhysicalRange()
    {
        var model = LoadBundled();
        var g2 = model.LookupG2("tsukuba_2000", "KK-SII", "dry");
        // Schema v5: the typical driving intensity q = V·|F| is in G·m/s
        // (~5–12 for an FJ lap at Tsukuba); the corner-mean entry is returned here.
        Assert.NotNull(g2);
        Assert.InRange(g2!.Value.Value, 2.0, 30.0);
        Assert.True(model.HasPrediction("tsukuba_2000", "KK-SII", "dry"));
    }

    [Fact]
    public void Lookups_AnUnknownTrackOrThePooledCar_HaveNoRow()
    {
        // No simulated row: no value (no track, global or default fallback)
        // and no prediction (#547).
        var model = LoadBundled();
        foreach (var (track, car) in new[] { ("zandvoort", "KK-SII"), ("tsukuba_2000", "FJ") })
        {
            Assert.Null(model.LookupG2(track, car, "dry"));
            Assert.Null(model.LookupLapTime(track, car, "dry"));
            Assert.Null(model.LookupOutlap(track, car, "dry"));
            Assert.Null(model.PaceStatus(track, car, "dry", 60.0));
            Assert.False(model.HasPrediction(track, car, "dry"));
        }
    }

    [Fact]
    public void LookupLapTime_Tsukuba_KKSII_Dry_IsInPhysicalRange()
    {
        var model = LoadBundled();
        var lt = model.LookupLapTime("tsukuba_2000", "KK-SII", "dry");
        // Tsukuba FJ typical lap ~ 60-70 s
        Assert.NotNull(lt);
        Assert.InRange(lt!.Value.ValueSeconds, 40.0, 90.0);
    }
}
