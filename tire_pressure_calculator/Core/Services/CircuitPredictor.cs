using System;
using System.Collections.Generic;
using TirePressureCalculator.Services.Modeling;

namespace TirePressureCalculator.Services;

/// <summary>
/// Per-corner cold-pressure predictor. C# port of
/// <c>predict_cold_pressure(...)</c> from
/// <c>src/motorsports_data_notebook/tire_model/predict.py</c>.
///
/// One <see cref="CircuitPredictor"/> wraps one <see cref="TireModel"/>;
/// callers reuse it across the four corners and across input changes.
/// </summary>
public sealed class CircuitPredictor
{
    private readonly TireModel _model;

    public CircuitPredictor(TireModel model) => _model = model;

    public TireModel Model => _model;

    /// <summary>
    /// Predict a single corner. Returns the recommended cold pressure (bar
    /// gauge) plus the intermediate quantities the UI displays. The entries
    /// are the simulated rows of the exact cell (track, car, condition); a
    /// cell without them throws <see cref="NoPredictionException"/> (#547).
    /// </summary>
    public CornerPrediction Predict(
        string track,
        string car,
        string condition,
        int lapWithinStint,
        double ambientTempC,
        double? trackTempC,
        double? cloudCoverPct,
        string corner,
        double targetHotPressureBar,
        double? coldTireTempC = null,
        double? targetLapTimeS = null,
        string? compound = null,
        bool includeOutlap = true,
        double? outlapTimeS = null)
    {
        ArgumentNullException.ThrowIfNull(track);
        ArgumentNullException.ThrowIfNull(car);
        ArgumentNullException.ThrowIfNull(condition);
        ArgumentNullException.ThrowIfNull(corner);

        var cond = condition.ToLowerInvariant();
        if (!TireModel.IsTrackCondition(cond))
            throw new ArgumentException(
                $"track_condition must be dry or wet; got '{condition}'", nameof(condition));

        // The constants are the car the model was fitted as; the entries
        // (heat, pace curve, lap time, out-lap) are the simulated rows of the
        // car asked for, at the exact cell, and nothing else (#547).
        var entryCar = car;
        car = _model.ResolveCar(car);
        if (!_model.HasPrediction(track, entryCar, cond))
            throw new NoPredictionException(track, entryCar, cond);

        // One tire on all four corners — the compound applies to every corner.
        var k = _model.LookupK(car, corner, cond);
        if (compound is not null && _model.LookupCompoundK(car, compound, corner, cond) is KLookup ck)
            k = ck;
        var tau = _model.LookupTau(car, corner, cond);
        // The circuit enters only through its per-corner heat input (v5 has
        // no track constant); a row without the map gives its mean.
        var g2 = _model.LookupG2(track, entryCar, cond, corner)
            ?? throw new NoPredictionException(track, entryCar, cond);
        var lap = _model.LookupLapTime(track, entryCar, cond)
            ?? throw new NoPredictionException(track, entryCar, cond);

        // T_road: user-supplied → sun-cover proxy → fall back to T_air.
        double tRoadC = trackTempC ?? EnergyBalance.TRoadProxyC(
            tAirC: ambientTempC,
            cloudCoverPct: cloudCoverPct,
            sunFactor: _model.SunFactorDefault,
            deltaSunMaxC: _model.DeltaSunMaxC);
        double tEffC = EnergyBalance.TEffectiveC(ambientTempC, tRoadC, _model.WRoad);

        // "What's the tire at right now?" — Gay-Lussac cold side AND the
        // warmup curve's initial condition (a rested tire sits at T_air).
        double tColdC = coldTireTempC ?? ambientTempC;
        double tStartC = tColdC;

        // Target-lap-time feature: pace sets both time-on-track and tire energy.
        double g2Scale = 1.0;
        string? g2PaceSource = null;
        double lapTimeForClockS = lap.ValueSeconds;
        double g2Value = g2.Value;
        if (targetLapTimeS is double target)
        {
            if (target <= 0)
                throw new ArgumentOutOfRangeException(
                    nameof(targetLapTimeS), target, "target lap time must be > 0");
            var pace = _model.ComputeG2PaceScale(track, entryCar, cond, lap.ValueSeconds, target, corner);
            g2Scale = pace.Scale;
            g2PaceSource = pace.Source;
            g2Value *= g2Scale;
            lapTimeForClockS = target;
        }

        // Time at the end of flying lap N; the out-lap is a separate segment.
        double tAtLapNs = (double)lapWithinStint * lapTimeForClockS;
        double outlapS = 0.0;
        double outlapG2 = 0.0;
        string? outlapSource = null;
        if (includeOutlap)
        {
            var o = _model.LookupOutlap(track, entryCar, cond, corner)
                ?? throw new NoPredictionException(track, entryCar, cond);
            outlapS = o.MovingSeconds;
            outlapG2 = o.G2;
            outlapSource = TireModel.Sim;
            if (outlapTimeS is double ov)
            {
                if (ov < 0)
                    throw new ArgumentOutOfRangeException(nameof(outlapTimeS), ov, "outlap time must be >= 0");
                outlapS = ov;
                outlapSource = TireModel.Sim + "+override";
            }
        }
        var paceStatus = _model.PaceStatus(track, entryCar, cond, lapTimeForClockS);

        double warmupFrac = tau.ValueSeconds > 0
            ? 1.0 - Math.Exp(-tAtLapNs / tau.ValueSeconds)
            : 0.0;
        double deltaTInf = k.ValueKelvinPerG2 * g2Value;
        var (tAfterOutlapC, tHotC) = EnergyBalance.WarmupTwoStageC(
            tOutlapS: outlapS,
            g2Outlap: outlapG2,
            tFlyingS: tAtLapNs,
            g2Flying: g2Value,
            tEffC: tEffC,
            kKelvinPerG2: k.ValueKelvinPerG2,
            tauSec: tau.ValueSeconds,
            tStartC: tStartC);

        double cold = EnergyBalance.GayLussacColdPressureBar(
            targetHotPressureBar: targetHotPressureBar,
            tHotC: tHotC,
            tColdC: tColdC,
            pAtmBar: _model.PAtmBar);

        return new CornerPrediction(
            Corner: corner,
            ColdPressureBar: cold,
            PredictedHotTempC: tHotC,
            TargetHotPressureBar: targetHotPressureBar,
            KKelvinPerG2: k.ValueKelvinPerG2,
            TauSec: tau.ValueSeconds,
            G2Typ: g2Value,
            LapTimeTypS: lap.ValueSeconds,
            TAtLapNs: tAtLapNs,
            WarmupFrac: warmupFrac,
            DeltaTInfKelvin: deltaTInf,
            TEffC: tEffC,
            TAirC: ambientTempC,
            TRoadC: tRoadC,
            TColdC: tColdC,
            TStartC: tStartC,
            KSourceBucket: k.SourceBucket,
            KFromPrior: k.FromPrior,
            KNSamples: k.NSamples,
            TargetLapTimeS: targetLapTimeS,
            G2Scale: g2Scale,
            G2PaceSource: g2PaceSource,
            OutlapTimeS: outlapS,
            OutlapG2: outlapG2,
            OutlapSource: outlapSource,
            TAfterOutlapC: tAfterOutlapC,
            PaceStatus: paceStatus);
    }
}

public sealed record CornerPrediction(
    string Corner,
    double ColdPressureBar,
    double PredictedHotTempC,
    double TargetHotPressureBar,
    double KKelvinPerG2,
    double TauSec,
    double G2Typ,
    double LapTimeTypS,
    double TAtLapNs,
    double WarmupFrac,
    double DeltaTInfKelvin,
    double TEffC,
    double TAirC,
    double TRoadC,
    double TColdC,
    double TStartC,
    string KSourceBucket,
    bool KFromPrior,
    int KNSamples,
    double? TargetLapTimeS = null,
    double G2Scale = 1.0,
    string? G2PaceSource = null,
    double OutlapTimeS = 0.0,
    double OutlapG2 = 0.0,
    string? OutlapSource = null,
    double? TAfterOutlapC = null,
    // The simulated pace curve's status at the lap time ("ok",
    // "outside_support", "no_solution"); null for a row without a curve.
    // OutlapSource is "sim" or "sim+override" (null: no out-lap integrated).
    string? PaceStatus = null);
