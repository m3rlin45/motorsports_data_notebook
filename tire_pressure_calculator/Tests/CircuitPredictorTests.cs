using System.IO;
using System.Text.Json;
using TirePressureCalculator.Services;
using TirePressureCalculator.Services.Modeling;

namespace TirePressureCalculator.Tests;

public class CircuitPredictorTests
{
    private static readonly string[] Corners = { "fl", "fr", "rl", "rr" };

    private static CircuitPredictor LoadPredictor() =>
        new(TireModelLoader.LoadEmbedded(typeof(TireModel).Assembly));

    // ---------- Python parity: same inputs, same per-corner cold pressure ----------

    [Fact]
    public void Predict_MatchesPythonOutputOnVendoredFixture()
    {
        var fixturePath = Path.Combine(
            Path.GetDirectoryName(typeof(CircuitPredictorTests).Assembly.Location)!,
            "Fixtures", "python_predictions.json");
        Assert.True(File.Exists(fixturePath),
            $"Fixture not found at {fixturePath}. Re-generate with the script in CircuitPredictorTests.");

        using var stream = File.OpenRead(fixturePath);
        var cases = JsonSerializer.Deserialize<List<FixtureCase>>(stream)
            ?? throw new InvalidDataException("Fixture deserialized to null");
        Assert.NotEmpty(cases);

        var predictor = LoadPredictor();
        foreach (var c in cases)
        {
            if (c.NoPrediction)
            {
                // a cell the simulation does not answer: refused, as the
                // predictor refuses it (#547)
                Assert.False(predictor.Model.HasPrediction(
                    c.Inputs.Track, c.Inputs.Car, c.Inputs.TrackCondition.ToLowerInvariant()), c.Label);
                foreach (var corner in Corners)
                {
                    var e = Assert.Throws<NoPredictionException>(() => predictor.Predict(
                        track: c.Inputs.Track,
                        car: c.Inputs.Car,
                        condition: c.Inputs.TrackCondition,
                        lapWithinStint: c.Inputs.LapWithinStint,
                        ambientTempC: c.Inputs.AmbientTempC,
                        trackTempC: c.Inputs.TrackTempC,
                        cloudCoverPct: c.Inputs.CloudCoverPct,
                        corner: corner,
                        targetHotPressureBar: c.Inputs.TargetHotPressureBar,
                        coldTireTempC: c.Inputs.ColdTireTempC,
                        targetLapTimeS: c.Inputs.TargetLapTimeS,
                        compound: c.Inputs.Compound));
                    Assert.Equal((c.Inputs.Track, c.Inputs.Car), (e.Track, e.Car));
                }
                continue;
            }
            Assert.True(c.Corners is not null, $"[{c.Label}] a prediction case without corners");
            foreach (var corner in Corners)
            {
                var prediction = predictor.Predict(
                    track: c.Inputs.Track,
                    car: c.Inputs.Car,
                    condition: c.Inputs.TrackCondition,
                    lapWithinStint: c.Inputs.LapWithinStint,
                    ambientTempC: c.Inputs.AmbientTempC,
                    trackTempC: c.Inputs.TrackTempC,
                    cloudCoverPct: c.Inputs.CloudCoverPct,
                    corner: corner,
                    targetHotPressureBar: c.Inputs.TargetHotPressureBar,
                    coldTireTempC: c.Inputs.ColdTireTempC,
                    targetLapTimeS: c.Inputs.TargetLapTimeS,
                    compound: c.Inputs.Compound);
                var py = c.Corners![corner];
                Assert.True(
                    Math.Abs(prediction.ColdPressureBar - py.ColdPressureBar) < 1e-3,
                    $"[{c.Label}/{corner}] cold pressure C#={prediction.ColdPressureBar:F6} " +
                    $"vs Python={py.ColdPressureBar:F6}");
                Assert.True(
                    Math.Abs(prediction.PredictedHotTempC - py.PredictedHotTempC) < 1e-2,
                    $"[{c.Label}/{corner}] predicted hot temp C#={prediction.PredictedHotTempC:F4} " +
                    $"vs Python={py.PredictedHotTempC:F4}");
                Assert.Equal(string.Join(", ", py.KSourceBucket),
                    StripParens(prediction.KSourceBucket));
                if (py.G2Scale is double expectedScale)
                {
                    Assert.True(Math.Abs(prediction.G2Scale - expectedScale) < 1e-9,
                        $"[{c.Label}/{corner}] g2 scale C#={prediction.G2Scale:F6} " +
                        $"vs Python={expectedScale:F6}");
                    Assert.Equal(c.G2PaceSource, prediction.G2PaceSource);
                }
                Assert.Equal(c.PaceStatus, prediction.PaceStatus);
            }
        }
        // the fixture pins both kinds of case
        Assert.Contains(cases, c => c.NoPrediction);
        Assert.Contains(cases, c => !c.NoPrediction);
    }

    private static string StripParens(string bucket) =>
        bucket.TrimStart('(').TrimEnd(')');

    // ---------- Targeted unit tests mirroring predict.py tests ----------

    [Fact]
    public void Predict_Wet_ResolvesThroughTheConditionChain()
    {
        var p = LoadPredictor();
        var result = p.Predict(
            track: "tsukuba_2000",
            car: "KK-SII",
            condition: "wet",
            lapWithinStint: 5,
            ambientTempC: 15.0,
            trackTempC: null,
            cloudCoverPct: 100.0,
            corner: "fl",
            targetHotPressureBar: 1.7);
        // Rain buckets are fitted on their own when they have enough sessions
        // and fall back to dry (wet → dry) otherwise; either way the
        // lookup must land on a fitted (FJ, fl, *) bucket, never a prior.
        Assert.Contains("(FJ, fl,", result.KSourceBucket);
        Assert.False(result.KFromPrior);
    }

    [Fact]
    public void Predict_ColdTireTempOverride_IsTheWarmupStartAndGayLussacColdSide()
    {
        var p = LoadPredictor();
        var noOverride = p.Predict(
            track: "tsukuba_2000", car: "KK-SII", condition: "dry",
            lapWithinStint: 5, ambientTempC: 15.0,
            trackTempC: null, cloudCoverPct: 100.0,
            corner: "fl", targetHotPressureBar: 1.7);
        var warmTire = p.Predict(
            track: "tsukuba_2000", car: "KK-SII", condition: "dry",
            lapWithinStint: 5, ambientTempC: 15.0,
            trackTempC: null, cloudCoverPct: 100.0,
            corner: "fl", targetHotPressureBar: 1.7,
            coldTireTempC: 25.0);

        // T_eff is an ambient property and must not change.
        Assert.Equal(noOverride.TEffC, warmTire.TEffC, precision: 9);
        // The current tire temp is both the cold side and the warmup start.
        Assert.Equal(15.0, noOverride.TColdC, precision: 9);
        Assert.Equal(15.0, noOverride.TStartC, precision: 9);
        Assert.Equal(25.0, warmTire.TColdC, precision: 9);
        Assert.Equal(25.0, warmTire.TStartC, precision: 9);
        // A warmer start ends the lap hotter by the decayed start excess; the
        // decay runs over the out-lap segment plus the flying laps.
        double decay = Math.Exp(-(noOverride.OutlapTimeS + noOverride.TAtLapNs) / noOverride.TauSec);
        Assert.Equal(10.0 * decay, warmTire.PredictedHotTempC - noOverride.PredictedHotTempC, precision: 9);
        // Higher T_cold → higher recommended cold pressure (P/T const).
        Assert.True(warmTire.ColdPressureBar > noOverride.ColdPressureBar);
    }

    [Theory]
    [InlineData("monsoon")]
    [InlineData("damp")] // the third state of models before 2026-12-12
    [InlineData("Damp")]
    public void Predict_RejectsAConditionOtherThanDryOrWet(string condition)
    {
        var p = LoadPredictor();
        var e = Assert.Throws<ArgumentException>(() => p.Predict(
            track: "tsukuba_2000", car: "KK-SII", condition: condition,
            lapWithinStint: 5, ambientTempC: 15.0,
            trackTempC: null, cloudCoverPct: null,
            corner: "fl", targetHotPressureBar: 1.7));
        Assert.StartsWith($"track_condition must be dry or wet; got '{condition}'", e.Message);
    }

    [Fact]
    public void Predict_AcceptsDryAndWetInAnyCase()
    {
        var p = LoadPredictor();
        foreach (var condition in new[] { "dry", "wet", "DRY", "Wet" })
        {
            var q = p.Predict(
                track: "tsukuba_2000", car: "KK-SII", condition: condition,
                lapWithinStint: 5, ambientTempC: 15.0,
                trackTempC: null, cloudCoverPct: null,
                corner: "fl", targetHotPressureBar: 1.7);
            Assert.True(double.IsFinite(q.ColdPressureBar), condition);
        }
    }

    [Fact]
    public void Predict_CrossTrack_UsesSameKAndTauDifferentPerCornerQ()
    {
        var p = LoadPredictor();
        var tsk = p.Predict(
            track: "tsukuba_2000", car: "KK-SII", condition: "dry",
            lapWithinStint: 5, ambientTempC: 18.0,
            trackTempC: null, cloudCoverPct: 50.0,
            corner: "fl", targetHotPressureBar: 1.7);
        var fuji = p.Predict(
            track: "fuji", car: "KK-SII", condition: "dry",
            lapWithinStint: 5, ambientTempC: 18.0,
            trackTempC: null, cloudCoverPct: 50.0,
            corner: "fl", targetHotPressureBar: 1.7);
        Assert.Equal(tsk.KKelvinPerG2, fuji.KKelvinPerG2, precision: 9);
        Assert.Equal(tsk.TauSec, fuji.TauSec, precision: 9);
        // Schema v5 carries no track constant: the circuit enters through
        // its per-corner driving intensity instead.
        Assert.NotEqual(tsk.G2Typ, fuji.G2Typ);
        Assert.NotEqual(tsk.PredictedHotTempC, fuji.PredictedHotTempC);
    }

    // ---------- Schema v5: per-corner heat inputs ----------

    // Tiny synthetic v5 artifact: one car, one track, every corner sharing
    // the same K/tau so any hot-temp difference comes from q_typ_by_corner /
    // outlap_q_by_corner alone. Its entry rows are simulated (the only rows
    // a prediction reads, #547).
    private static TireModel SyntheticV5Model(bool withPerCorner, bool withCornerPace = false)
    {
        var corners = new[] { "fl", "fr", "rl", "rr" };
        var dto = new TireModelDto(
            SchemaVersion: 5,
            FitAtUtc: "2026-10-08T00:00:00Z",
            ModelForm: "synthetic",
            GayLussac: new GayLussacConfigDto(1.0, 273.15, "T_air"),
            EnergyBalance: new EnergyBalanceConfigDto(0.2, false, new TRoadProxyConfigDto("x", 10.0, 1.0)),
            Conditions: new ConditionsConfigDto(new[] { "dry", "wet" }, "dry"),
            Corners: corners,
            MinSamplesPerBucket: 5,
            PriorsWhenNoFit: new PriorsDto(240.0, 60.0),
            TauSecByCarCornerCond: corners.Select(c =>
                new TauEntryDto("Car", c, "dry", 300.0, 0.0, 10, false)).ToList(),
            KBuckets: corners.Select(c =>
                new KBucketEntryDto(new KBucketKeyDto("Car", c, "dry"), 40.0, 0.0, 10, false, false)).ToList(),
            G2TypByTrackCarCond: new[]
            {
                new G2EntryDto("synth", "Car", "dry", 1.0, 10,
                    G2VsLapTime: new G2CurveDto(new[] { 50.0, 60.0, 70.0 }, new[] { 1.4, 1.0, 0.7 }, 10,
                        G2ByCorner: withCornerPace
                            ? new Dictionary<string, double[]> { ["fl"] = new[] { 2.0, 1.0, 0.5 } }
                            : null),
                    QTypByCorner: withPerCorner
                        ? new Dictionary<string, double> { ["fl"] = 1.3, ["fr"] = 0.9, ["rl"] = 1.1, ["rr"] = 0.7 }
                        : null,
                    Source: "sim"),
            },
            LapTimeTypByTrackCarCond: new[] { new LapTimeEntryDto("synth", "Car", "dry", 60.0, 10, Source: "sim") },
            OutlapTypByTrackCarCond: new[]
            {
                new OutlapEntryDto("synth", "Car", "dry", 90.0, 0.4, 10,
                    OutlapQByCorner: withPerCorner
                        ? new Dictionary<string, double> { ["fl"] = 0.6, ["fr"] = 0.3, ["rl"] = 0.5, ["rr"] = 0.2 }
                        : null,
                    Source: "sim"),
            },
            G2LapTimeModel: new G2LapTimeModelDto("sector_curve", "x", 3.0, new MultiplierClampDto(0.4, 2.5)));
        return new TireModel(dto);
    }

    private static CornerPrediction PredictSynthetic(
        CircuitPredictor p, string corner, double? targetLapTimeS = null) => p.Predict(
            track: "synth", car: "Car", condition: "dry",
            lapWithinStint: 5, ambientTempC: 20.0,
            trackTempC: null, cloudCoverPct: 100.0,
            corner: corner, targetHotPressureBar: 1.8,
            targetLapTimeS: targetLapTimeS);

    [Fact]
    public void Predict_V5_PerCornerHeatInputsDriveTheCornerPrediction()
    {
        var p = new CircuitPredictor(SyntheticV5Model(withPerCorner: true));
        var fl = PredictSynthetic(p, "fl");
        var rr = PredictSynthetic(p, "rr");

        // Same K and tau: only the per-corner heat input differs.
        Assert.Equal(fl.KKelvinPerG2, rr.KKelvinPerG2);
        Assert.Equal(fl.TauSec, rr.TauSec);
        Assert.Equal(1.3, fl.G2Typ);
        Assert.Equal(0.7, rr.G2Typ);
        Assert.Equal(0.6, fl.OutlapG2);
        Assert.Equal(0.2, rr.OutlapG2);
        Assert.True(fl.PredictedHotTempC > rr.PredictedHotTempC, "FL (hotter corner) ends hotter");
        Assert.True(fl.ColdPressureBar < rr.ColdPressureBar);

        // The pace multiplier applies to the per-corner value exactly as to g2_typ.
        var flFast = PredictSynthetic(p, "fl", targetLapTimeS: 55.0);
        Assert.Equal("curve", flFast.G2PaceSource);
        Assert.True(flFast.G2Scale > 1.0);
        Assert.Equal(1.3 * flFast.G2Scale, flFast.G2Typ, precision: 12);
    }

    [Fact]
    public void Predict_PerCornerPaceCurveScalesEachCornerByItsOwnSeries()
    {
        // The simulated-lap curve carries one series per corner: a corner
        // with its own series uses it, a corner without falls back to the
        // corner-mean g2. Both anchor at 1 at the typical lap time.
        var p = new CircuitPredictor(SyntheticV5Model(withPerCorner: true, withCornerPace: true));
        var flFast = PredictSynthetic(p, "fl", targetLapTimeS: 50.0);
        var frFast = PredictSynthetic(p, "fr", targetLapTimeS: 50.0);
        Assert.Equal("curve", flFast.G2PaceSource);
        Assert.Equal(2.0, flFast.G2Scale, precision: 12);
        Assert.Equal(1.4, frFast.G2Scale, precision: 12);
        Assert.Equal(1.0, PredictSynthetic(p, "fl", targetLapTimeS: 60.0).G2Scale, precision: 12);
    }

    [Fact]
    public void Predict_V5_EntriesWithoutPerCornerFieldsFallBackToTheMean()
    {
        var p = new CircuitPredictor(SyntheticV5Model(withPerCorner: false));
        var fl = PredictSynthetic(p, "fl");
        var rr = PredictSynthetic(p, "rr");
        Assert.Equal(1.0, fl.G2Typ);
        Assert.Equal(1.0, rr.G2Typ);
        Assert.Equal(0.4, fl.OutlapG2);
        Assert.Equal(fl.PredictedHotTempC, rr.PredictedHotTempC);
        Assert.Equal(fl.ColdPressureBar, rr.ColdPressureBar);
    }

    // ---------- Entries per raw car (#383) and the one lookup (#547) ----------

    // SyntheticV5Model's "Car" pooling two raw cars, RawA and RawB: RawA has
    // its own dry entry at "synth" (heat, lap time, pace curve, out-lap),
    // RawB has none; the pooled car also has a wet entry (heat and lap time,
    // no out-lap). Its rows are logged ones (no source), as a fold's model
    // holds them; Simulated marks them simulated. Same numbers as the
    // Python tests.
    private static TireModelDto RawCarDto(bool withRawTables = true)
    {
        var dto = SyntheticV5Model(withPerCorner: false).Dto;
        return dto with
        {
            CarAliases = new Dictionary<string, string> { ["RawA"] = "Car", ["RawB"] = "Car" },
            G2TypByTrackCarCond = dto.G2TypByTrackCarCond.Select(r => r with { Source = null })
                .Append(new G2EntryDto("synth", "Car", "wet", 0.6, 10)).ToList(),
            LapTimeTypByTrackCarCond = dto.LapTimeTypByTrackCarCond.Select(r => r with { Source = null })
                .Append(new LapTimeEntryDto("synth", "Car", "wet", 65.0, 10)).ToList(),
            OutlapTypByTrackCarCond = dto.OutlapTypByTrackCarCond!.Select(r => r with { Source = null }).ToList(),
            G2TypByTrackRawCarCond = withRawTables
                ? new[]
                {
                    new G2EntryDto("synth", "RawA", "dry", 1.2, 4,
                        G2VsLapTime: new G2CurveDto(new[] { 50.0, 70.0 }, new[] { 2.0, 1.0 }, 4)),
                }
                : null,
            LapTimeTypByTrackRawCarCond = withRawTables
                ? new[] { new LapTimeEntryDto("synth", "RawA", "dry", 58.0, 4) }
                : null,
            OutlapTypByTrackRawCarCond = withRawTables
                ? new[] { new OutlapEntryDto("synth", "RawA", "dry", 80.0, 0.5, 2) }
                : null,
        };
    }

    // dto with every entry row marked simulated.
    private static TireModelDto Simulated(TireModelDto d) => d with
    {
        G2TypByTrackCarCond = d.G2TypByTrackCarCond.Select(r => r with { Source = "sim" }).ToList(),
        G2TypByTrackRawCarCond = d.G2TypByTrackRawCarCond?.Select(r => r with { Source = "sim" }).ToList(),
        LapTimeTypByTrackCarCond = d.LapTimeTypByTrackCarCond.Select(r => r with { Source = "sim" }).ToList(),
        LapTimeTypByTrackRawCarCond = d.LapTimeTypByTrackRawCarCond?.Select(r => r with { Source = "sim" }).ToList(),
        OutlapTypByTrackCarCond = d.OutlapTypByTrackCarCond?.Select(r => r with { Source = "sim" }).ToList(),
        OutlapTypByTrackRawCarCond = d.OutlapTypByTrackRawCarCond?.Select(r => r with { Source = "sim" }).ToList(),
    };

    private static CornerPrediction PredictRaw(
        CircuitPredictor p, string car, string condition = "dry", string track = "synth",
        bool includeOutlap = true) => p.Predict(
            track: track, car: car, condition: condition,
            lapWithinStint: 5, ambientTempC: 20.0,
            trackTempC: null, cloudCoverPct: 100.0,
            corner: "fl", targetHotPressureBar: 1.8,
            targetLapTimeS: 60.0, includeOutlap: includeOutlap);

    [Fact]
    public void Predict_RawCar_ReadsItsOwnSimulatedRowsAndThePooledConstants()
    {
        var p = new CircuitPredictor(new TireModel(Simulated(RawCarDto())));
        var own = PredictRaw(p, "RawA");
        var pooled = PredictRaw(p, "Car");
        // its own heat along its own curve, anchored at its own lap time (1.6 at 58 s)
        Assert.Equal(1.2 * 1.5 / 1.6, own.G2Typ, precision: 12);
        Assert.Equal(58.0, own.LapTimeTypS);
        Assert.Equal("curve", own.G2PaceSource);
        Assert.Equal((80.0, 0.5, "sim"), (own.OutlapTimeS, own.OutlapG2, own.OutlapSource));
        Assert.Equal(1.0, pooled.G2Typ, precision: 12);
        Assert.Equal(60.0, pooled.LapTimeTypS);
        Assert.Equal(90.0, pooled.OutlapTimeS);
        // the constants are the pooled car's whichever name is given
        Assert.Equal(pooled.KSourceBucket, own.KSourceBucket);
        Assert.Equal(pooled.KKelvinPerG2, own.KKelvinPerG2);
        Assert.Equal(pooled.TauSec, own.TauSec);
    }

    [Theory]
    [InlineData("RawB", "dry", "synth")]          // a raw car with no row of its own: not the pooled car's
    [InlineData("RawA", "wet", "synth")]          // no wet row: not its dry one, nor the pooled wet
    [InlineData("Car", "wet", "synth")]           // a heat and lap-time row but no out-lap row
    [InlineData("RawB", "wet", "synth")]          // a raw car without its own row, where the pooled car has heat and lap time
    [InlineData("Nobody", "dry", "synth")]        // a car with no rows
    [InlineData("Car", "dry", "unknown_track")]   // a track with no rows
    public void Predict_ACellWithoutItsOwnSimulatedRows_IsNoPrediction(string car, string condition, string track)
    {
        var model = new TireModel(Simulated(RawCarDto()));
        Assert.False(model.HasPrediction(track, car, condition));
        foreach (var includeOutlap in new[] { true, false })
        {
            var e = Assert.Throws<NoPredictionException>(
                () => PredictRaw(new CircuitPredictor(model), car, condition, track, includeOutlap));
            Assert.Equal((track, car, condition), (e.Track, e.Car, e.Condition));
            Assert.StartsWith("no prediction", e.Message);
            Assert.IsAssignableFrom<InvalidOperationException>(e);
        }
    }

    [Fact]
    public void Predict_TheConditionIsCheckedBeforeTheCell()
    {
        var p = new CircuitPredictor(new TireModel(Simulated(RawCarDto())));
        Assert.Throws<ArgumentException>(() => PredictRaw(p, "Nobody", "damp"));
        // a condition in any case names the same cell
        Assert.Equal(PredictRaw(p, "RawA", "dry"), PredictRaw(p, "RawA", "DRY"));
    }

    [Fact]
    public void ALoggedRow_IsNeverRead()
    {
        // logged rows (no source, or "logged") answer nothing, at the exact
        // cell or anywhere else
        var logged = new TireModel(RawCarDto());
        foreach (var car in new[] { "RawA", "Car" })
        {
            Assert.Throws<NoPredictionException>(() => PredictRaw(new CircuitPredictor(logged), car));
            Assert.False(logged.HasPrediction("synth", car, "dry"));
            Assert.Null(logged.LookupG2("synth", car, "dry"));
            Assert.Null(logged.LookupLapTime("synth", car, "dry"));
            Assert.Null(logged.LookupOutlap("synth", car, "dry"));
            Assert.Null(logged.PaceStatus("synth", car, "dry", 60.0));
        }
        var explicitlyLogged = Simulated(RawCarDto());
        explicitlyLogged = explicitlyLogged with
        {
            OutlapTypByTrackRawCarCond = explicitlyLogged.OutlapTypByTrackRawCarCond!
                .Select(r => r with { Source = "logged" }).ToList(),
        };
        // a cell needs all three rows: heat, lap time and out-lap, even when
        // the out-lap is not integrated
        var model = new TireModel(explicitlyLogged);
        Assert.NotNull(model.LookupG2("synth", "RawA", "dry"));
        Assert.False(model.HasPrediction("synth", "RawA", "dry"));
        Assert.Throws<NoPredictionException>(
            () => PredictRaw(new CircuitPredictor(model), "RawA", includeOutlap: false));
    }

    [Fact]
    public void Predict_RawCar_WithoutTheRawCarTablesIsNoPrediction()
    {
        // a raw car's entries are in its own table only: an artifact without
        // the raw-car tables has none for it, and the pooled car's rows are
        // not its own
        var model = new TireModel(Simulated(RawCarDto(withRawTables: false)));
        Assert.True(model.HasPrediction("synth", "Car", "dry"));
        Assert.False(model.HasPrediction("synth", "RawA", "dry"));
        Assert.Throws<NoPredictionException>(() => PredictRaw(new CircuitPredictor(model), "RawA"));
    }

    // ---------- Simulated entries ----------

    // RawCarDto (its rows logged) with RawA's dry cell simulated beside them,
    // first or last in its tables: 14 knots from 50 s to 76 s, supported
    // from 54 s to 70 s, at a fed-use lap time of 57 s, with a simulated
    // out-lap of 70 s. Same numbers as the Python tests.
    private static readonly double[] SimKnots = Enumerable.Range(0, 14).Select(i => 50.0 + 2 * i).ToArray();
    private const double SimTyp = 57.0;
    private static double[] SimSeries(double k) => SimKnots.Select((_, i) => k / (1 + 0.07 * i)).ToArray();

    private static TireModelDto SimModelDto(bool withSupport = true, bool simFirst = false)
    {
        var dto = RawCarDto();
        var byCorner = new Dictionary<string, double[]>
        {
            ["fl"] = SimSeries(2.6),
            ["fr"] = SimSeries(1.9),
            ["rl"] = SimSeries(2.3),
            ["rr"] = SimSeries(1.7),
        };
        var mean = SimKnots.Select((_, i) => byCorner.Values.Average(v => v[i])).ToArray();
        var curve = new G2CurveDto(SimKnots, mean, 0, byCorner,
            withSupport ? new PaceSupportDto(54.0, 70.0) : null);
        var heat = new G2EntryDto("synth", "RawA", "dry", 2.0, 0, curve,
            new Dictionary<string, double> { ["fl"] = 2.3, ["fr"] = 1.7, ["rl"] = 2.0, ["rr"] = 1.5 },
            Source: "sim");
        var lap = new LapTimeEntryDto("synth", "RawA", "dry", SimTyp, 0, Source: "sim");
        var out_ = new OutlapEntryDto("synth", "RawA", "dry", 70.0, 0.4, 0, Source: "sim");
        IReadOnlyList<T> Beside<T>(IReadOnlyList<T>? rows, T row) =>
            simFirst ? new[] { row }.Concat(rows ?? Array.Empty<T>()).ToList()
                     : (rows ?? Array.Empty<T>()).Append(row).ToList();
        return dto with
        {
            G2TypByTrackRawCarCond = Beside(dto.G2TypByTrackRawCarCond, heat),
            LapTimeTypByTrackRawCarCond = Beside(dto.LapTimeTypByTrackRawCarCond, lap),
            OutlapTypByTrackRawCarCond = Beside(dto.OutlapTypByTrackRawCarCond, out_),
        };
    }

    private static double Linear(double x, IReadOnlyList<double> xs, IReadOnlyList<double> ys)
    {
        int i = 1;
        while (xs[i] < x) i++;
        return ys[i - 1] + (x - xs[i - 1]) / (xs[i] - xs[i - 1]) * (ys[i] - ys[i - 1]);
    }

    private static CornerPrediction PredictSim(
        CircuitPredictor p, string car, double? targetLapTimeS, string condition = "dry",
        string corner = "fl", bool includeOutlap = true, double? outlapTimeS = null) => p.Predict(
            track: "synth", car: car, condition: condition,
            lapWithinStint: 5, ambientTempC: 20.0,
            trackTempC: null, cloudCoverPct: 100.0,
            corner: corner, targetHotPressureBar: 1.8,
            targetLapTimeS: targetLapTimeS, includeOutlap: includeOutlap, outlapTimeS: outlapTimeS);

    [Fact]
    public void Predict_SimulatedEntry_KnotsOutlapAndPaceFlag()
    {
        var model = new TireModel(SimModelDto());
        var p = new CircuitPredictor(model);
        var hit = PredictSim(p, "RawA", 61.0);
        Assert.Equal("ok", hit.PaceStatus);
        Assert.Equal((70.0, 0.4, "sim"), (hit.OutlapTimeS, hit.OutlapG2, hit.OutlapSource));
        // the fed-use lap time is the prefill, and the 14 knots are read linearly
        Assert.Equal(new LapTimeLookup(SimTyp), model.LookupLapTime("synth", "RawA", "dry"));
        var fl = SimSeries(2.6);
        Assert.Equal(2.3 * Linear(61.0, SimKnots, fl) / Linear(SimTyp, SimKnots, fl), hit.G2Typ, precision: 12);
        // no target: the typical lap time's status
        Assert.Equal("ok", PredictSim(p, "RawA", null).PaceStatus);
        // outside the logged pace, either side, or past the slowest knot: answered, flagged
        foreach (var t in new[] { 52.0, 71.0, 80.0 })
        {
            var q = PredictSim(p, "RawA", t);
            Assert.Equal("outside_support", q.PaceStatus);
            Assert.True(double.IsFinite(q.ColdPressureBar));
        }
        // faster than the fastest knot: answered at it (the clamp), flagged
        var fast = PredictSim(p, "RawA", 47.0);
        Assert.Equal("no_solution", fast.PaceStatus);
        Assert.Equal(fl[0] / Linear(SimTyp, SimKnots, fl), fast.G2Scale, precision: 12);
        Assert.Equal(5 * 47.0, fast.TAtLapNs);
        // a sim curve without its support is outside it
        var bare = new CircuitPredictor(new TireModel(SimModelDto(withSupport: false)));
        Assert.Equal("outside_support", PredictSim(bare, "RawA", 61.0).PaceStatus);
        // no out-lap asked for: none integrated; an override replaces the duration
        var none = PredictSim(p, "RawA", null, includeOutlap: false);
        Assert.Equal((0.0, (string?)null), (none.OutlapTimeS, none.OutlapSource));
        var over = PredictSim(p, "RawA", null, outlapTimeS: 100.0);
        Assert.Equal((100.0, 0.4, "sim+override"), (over.OutlapTimeS, over.OutlapG2, over.OutlapSource));
    }

    [Fact]
    public void Predict_TheSourceDecides_NotThePlace()
    {
        // a simulated row beside a logged one at the same cell answers,
        // first or last in its table; the logged one is never read
        var last = PredictSim(new CircuitPredictor(new TireModel(SimModelDto())), "RawA", 61.0);
        var first = PredictSim(new CircuitPredictor(new TireModel(SimModelDto(simFirst: true))), "RawA", 61.0);
        Assert.Equal(last, first);
        Assert.Equal((SimTyp, 70.0), (first.LapTimeTypS, first.OutlapTimeS));
        // the cell's other condition and the pooled car have logged rows only:
        // no answer (no fallback wet -> dry, no pooled row)
        var p = new CircuitPredictor(new TireModel(SimModelDto()));
        foreach (var (car, cond) in new[] { ("RawA", "wet"), ("Car", "dry"), ("Car", "wet") })
            Assert.Throws<NoPredictionException>(() => PredictSim(p, car, 61.0, condition: cond));
    }

    [Fact]
    public void Pickers_OfferTheTracksAndCarsOfTheSimulatedHeatRows()
    {
        // a logged-only artifact offers nothing
        var logged = new TireModel(RawCarDto());
        Assert.Empty(logged.AvailableCars);
        Assert.Empty(logged.AvailableTracks);
        // RawA's simulated cell: RawA at synth; the pooled car is not offered
        var model = new TireModel(SimModelDto());
        Assert.Equal(new[] { "RawA" }, model.AvailableCars);
        Assert.Equal(new[] { "synth" }, model.AvailableTracks);
        Assert.Equal("RawA", model.SelectableCar("RawA"));
        Assert.Null(model.SelectableCar("Car"));
        Assert.Null(model.SelectableCar("Nobody"));
        Assert.Null(model.SelectableCar(null));
        // a pooled and a raw table both count, ordinal order
        var all = new TireModel(Simulated(RawCarDto()));
        Assert.Equal(new[] { "Car", "RawA" }, all.AvailableCars);
        // a track only a raw car's simulated rows cover is offered, and predicted
        var dto = SimModelDto();
        var simOnly = new TireModel(dto with
        {
            G2TypByTrackRawCarCond = dto.G2TypByTrackRawCarCond!
                .Append(dto.G2TypByTrackRawCarCond!.Single(r => r.Source == "sim") with { TrackCanonical = "simonly" }).ToList(),
            LapTimeTypByTrackRawCarCond = dto.LapTimeTypByTrackRawCarCond!
                .Append(dto.LapTimeTypByTrackRawCarCond!.Single(r => r.Source == "sim") with { TrackCanonical = "simonly" }).ToList(),
            OutlapTypByTrackRawCarCond = dto.OutlapTypByTrackRawCarCond!
                .Append(dto.OutlapTypByTrackRawCarCond!.Single(r => r.Source == "sim") with { TrackCanonical = "simonly" }).ToList(),
        });
        Assert.Equal(new[] { "simonly", "synth" }, simOnly.AvailableTracks);
        var q = new CircuitPredictor(simOnly).Predict("simonly", "RawA", "dry", 5, 20.0, null, null, "fl", 1.8);
        Assert.Equal(2.3, q.G2Typ);
    }

    private static JsonDocument EmbeddedModelJson()
    {
        var stream = typeof(TireModel).Assembly.GetManifestResourceStream("tire_model.json")
            ?? throw new InvalidDataException("no embedded tire_model.json");
        using (stream) return JsonDocument.Parse(stream);
    }

    [Fact]
    public void EntryCoverage_IsWhatThePredictorAnswers()
    {
        using var doc = EmbeddedModelJson();
        // An artifact without the coverage has none to check.
        if (!doc.RootElement.TryGetProperty("entry_coverage", out var cells)) return;
        var p = LoadPredictor();
        var model = p.Model;
        var offered = (from t in model.AvailableTracks
                       from c in model.AvailableCars
                       from k in model.AvailableConditions
                       select $"{t}|{c}|{k}").ToHashSet();
        var listed = new HashSet<string>();
        foreach (var cell in cells.EnumerateArray())
        {
            string Get(string key) => cell.GetProperty(key).GetString()!;
            var (track, car, cond) = (Get("track_canonical"), Get("car"), Get("condition"));
            var label = $"{track}/{car}/{cond}";
            listed.Add($"{track}|{car}|{cond}");
            // a cell is a prediction exactly when its heat, lap time and
            // out-lap are simulated (the regeneration script's check)
            bool simulated = new[] { Get("heat"), Get("lap_time"), Get("outlap") }.All(k => k == "sim");
            Assert.True(simulated == model.HasPrediction(track, car, cond), $"{label}: prediction");
            // a cell with no answer says why (#547)
            Assert.True(simulated != cell.TryGetProperty("reason", out _), $"{label}: reason");
            if (simulated)
                Assert.True(double.IsFinite(p.Predict(track, car, cond, 5, 18.0, null, null, "fl", 1.7).ColdPressureBar),
                    label);
            else
                Assert.Throws<NoPredictionException>(() => p.Predict(track, car, cond, 5, 18.0, null, null, "fl", 1.7));
        }
        // every offered cell is listed and answered; the others listed are
        // the cells with no answer (a pooled car, a car not simulated)
        Assert.True(offered.IsSubsetOf(listed), "entry_coverage lists every offered cell");
        foreach (var key in offered)
        {
            var parts = key.Split('|');
            Assert.True(model.HasPrediction(parts[0], parts[1], parts[2]), $"{key}: offered and answered");
        }
    }

    [Fact]
    public void ArtifactAttribution_IsTheUiString()
    {
        using var doc = EmbeddedModelJson();
        if (!doc.RootElement.TryGetProperty("simulation", out var sim)
            || !sim.TryGetProperty("attribution", out var attribution)) return;
        var localizer = TirePressureCalculator.Localization.Localizer.Instance;
        foreach (var lang in new[] { "en", "ja" })
        {
            localizer.SetPreference(lang);
            Assert.Equal(attribution.GetProperty(lang).GetString(), localizer["GsiAttribution"]);
        }
        localizer.SetPreference("en");
    }

    // ---------- Fixture DTOs (private; only used by the parity test) ----------

    private sealed record FixtureCase(
        [property: System.Text.Json.Serialization.JsonPropertyName("label")] string Label,
        [property: System.Text.Json.Serialization.JsonPropertyName("inputs")] FixtureInputs Inputs,
        // a no_prediction case has no corners, pace status or pace source
        [property: System.Text.Json.Serialization.JsonPropertyName("no_prediction")] bool NoPrediction,
        [property: System.Text.Json.Serialization.JsonPropertyName("corners")] Dictionary<string, FixtureCornerOutput>? Corners = null,
        [property: System.Text.Json.Serialization.JsonPropertyName("g2_pace_source")] string? G2PaceSource = null,
        [property: System.Text.Json.Serialization.JsonPropertyName("pace_status")] string? PaceStatus = null);

    private sealed record FixtureInputs(
        [property: System.Text.Json.Serialization.JsonPropertyName("track")] string Track,
        [property: System.Text.Json.Serialization.JsonPropertyName("car")] string Car,
        [property: System.Text.Json.Serialization.JsonPropertyName("track_condition")] string TrackCondition,
        [property: System.Text.Json.Serialization.JsonPropertyName("lap_within_stint")] int LapWithinStint,
        [property: System.Text.Json.Serialization.JsonPropertyName("ambient_temp_c")] double AmbientTempC,
        [property: System.Text.Json.Serialization.JsonPropertyName("track_temp_c")] double? TrackTempC,
        [property: System.Text.Json.Serialization.JsonPropertyName("cloud_cover_pct")] double? CloudCoverPct,
        [property: System.Text.Json.Serialization.JsonPropertyName("cold_tire_temp_c")] double? ColdTireTempC,
        [property: System.Text.Json.Serialization.JsonPropertyName("target_hot_pressure_bar")] double TargetHotPressureBar,
        [property: System.Text.Json.Serialization.JsonPropertyName("target_lap_time_s")] double? TargetLapTimeS = null,
        [property: System.Text.Json.Serialization.JsonPropertyName("compound")] string? Compound = null);

    private sealed record FixtureCornerOutput(
        [property: System.Text.Json.Serialization.JsonPropertyName("cold_pressure_bar")] double ColdPressureBar,
        [property: System.Text.Json.Serialization.JsonPropertyName("predicted_hot_temp_c")] double PredictedHotTempC,
        [property: System.Text.Json.Serialization.JsonPropertyName("K_source_bucket")] List<string> KSourceBucket,
        [property: System.Text.Json.Serialization.JsonPropertyName("g2_scale")] double? G2Scale = null);
}
