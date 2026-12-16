// Model-logic tests for the web calculator. Run with:
//   node --test tire_pressure_calculator/web/tests/
//
// The parity suite pins the JS port against the same Python-generated
// fixture the C# tests use (Tests/Fixtures/python_predictions.json),
// evaluated against the committed production model artifact.

import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

import {
  TireModel, predictCorner, conditionChain,
  gayLussacColdPressureBar, tRoadProxyC, tEffectiveC, warmupCurveC,
  adjustedHotTempC, cornerColdPressureBar, roundTo, predictCornerTrajectory,
  CAR_K_X_MULTIPLIER,
} from '../js/model.js';

const readJson = (relPath) =>
  JSON.parse(readFileSync(new URL(relPath, import.meta.url), 'utf8'));

const modelDto = readJson('../../../data/tire_dataset/tire_model.json');
const fixture = readJson('../../Tests/Fixtures/python_predictions.json');

test('parity with Python predictor fixture', () => {
  const model = new TireModel(modelDto);
  for (const testCase of fixture) {
    const inputs = testCase.inputs;
    for (const [corner, expected] of Object.entries(testCase.corners)) {
      const prediction = predictCorner(model, {
        track: inputs.track,
        car: inputs.car,
        condition: inputs.track_condition,
        lapWithinStint: inputs.lap_within_stint,
        ambientTempC: inputs.ambient_temp_c,
        cloudCoverPct: inputs.cloud_cover_pct ?? null,
        corner,
        targetHotPressureBar: inputs.target_hot_pressure_bar,
        coldTireTempC: inputs.cold_tire_temp_c ?? null,
        targetLapTimeS: inputs.target_lap_time_s ?? null,
        compound: inputs.compound ?? null,
      });
      const label = `${testCase.label}/${corner}`;
      assert.ok(
        Math.abs(prediction.coldPressureBar - expected.cold_pressure_bar) < 1e-3,
        `${label}: cold ${prediction.coldPressureBar} != ${expected.cold_pressure_bar}`);
      assert.ok(
        Math.abs(prediction.predictedHotTempC - expected.predicted_hot_temp_c) < 1e-2,
        `${label}: hot ${prediction.predictedHotTempC} != ${expected.predicted_hot_temp_c}`);
      assert.equal(
        prediction.kSourceBucket,
        `(${expected.K_source_bucket.join(', ')})`,
        `${label}: K source bucket`);
      if (expected.g2_scale !== undefined) {
        assert.ok(
          Math.abs(prediction.g2Scale - expected.g2_scale) < 1e-9,
          `${label}: g2 scale ${prediction.g2Scale} != ${expected.g2_scale}`);
        assert.equal(prediction.g2PaceSource, testCase.g2_pace_source, `${label}: pace source`);
      }
      if (testCase.uses_simulation !== undefined) {
        assert.deepEqual(
          { heat: prediction.heatProvenance, lap_time: prediction.lapTimeProvenance,
            outlap: prediction.outlapProvenance },
          testCase.provenance, `${label}: provenance`);
        assert.equal(prediction.usesSimulation, testCase.uses_simulation, `${label}: attribution`);
        assert.equal(prediction.paceStatus, testCase.pace_status, `${label}: pace status`);
      }
    }
  }
});

test('rejects unsupported schema versions', () => {
  // v4 and below carried K values fitted against the per-track c_track,
  // which v5 dropped; only v5 loads.
  for (const v of [1, 2, 3, 4, 6]) {
    assert.throws(() => new TireModel({ ...modelDto, schema_version: v }), /schema_version/, `schema v${v}`);
  }
  assert.doesNotThrow(() => new TireModel({ ...modelDto, schema_version: 5 }));
});

test('legacy c_track keys in a v5 artifact are ignored', () => {
  // An artifact written by an older trainer may still carry the keys (all
  // 1.0); the model never reads them.
  const withLegacy = {
    ...modelDto, schema_version: 5,
    priors_when_no_fit: { ...modelDto.priors_when_no_fit, c_track: 1.0 },
    c_track_by_track: [{ track_canonical: 'synth', value: 1.0, stderr: 0, n_buckets_used: 4, anchor: true }],
  };
  const model = new TireModel(withLegacy);
  assert.ok(!model.availableTracks.includes('synth'), 'c_track_by_track no longer feeds the track list');
  assert.equal(typeof model.lookupCTrack, 'undefined');
});

// Tiny synthetic v5 artifact: one car, one track, with per-corner heat
// inputs on the exact (track, car, dry) entries. Every corner shares the
// same K/tau so any hot-temp difference comes from q_typ_by_corner /
// outlap_q_by_corner alone.
function syntheticV5Model({ withPerCorner = true } = {}) {
  const corners = ['fl', 'fr', 'rl', 'rr'];
  const g2Entry = {
    track_canonical: 'synth', car: 'Car', condition: 'dry', g2_typ: 1.0, n_laps_used: 10,
    g2_vs_lap_time: { lap_time_s: [50, 60, 70], g2: [1.4, 1.0, 0.7], n_laps: 10 },
  };
  const outlapEntry = {
    track_canonical: 'synth', car: 'Car', condition: 'dry',
    outlap_moving_s: 90, outlap_g2: 0.4, n_laps_used: 10,
  };
  if (withPerCorner) {
    g2Entry.q_typ_by_corner = { fl: 1.3, fr: 0.9, rl: 1.1, rr: 0.7 };
    outlapEntry.outlap_q_by_corner = { fl: 0.6, fr: 0.3, rl: 0.5, rr: 0.2 };
  }
  return {
    schema_version: 5,
    fit_at_utc: '2026-10-08T00:00:00Z',
    model_form: 'synthetic',
    gay_lussac: { p_atm_bar: 1.0, t_zero_c_to_k: 273.15, t_cold_uses: 'T_air' },
    energy_balance: {
      w_road: 0.2, w_road_fitted: false,
      t_road_proxy: { formula: 'x', delta_sun_max_c: 10.0, sun_factor_default: 1.0 },
    },
    conditions: { values: ['dry', 'wet'], default: 'dry' },
    corners,
    min_samples_per_bucket: 5,
    priors_when_no_fit: { tau_sec_seconds: 240.0, K_kelvin_per_g2: 60.0 },
    tau_sec_by_car_corner_cond: corners.map((corner) => ({
      car: 'Car', corner, condition: 'dry', value_seconds: 300.0, stderr_seconds: 0,
      n_samples_used: 10, from_prior: false,
    })),
    K_buckets: corners.map((corner) => ({
      key: { car: 'Car', corner, condition: 'dry' }, value_kelvin_per_g2: 40.0,
      stderr_kelvin_per_g2: 0, n_samples: 10, from_prior: false, from_single_track: false,
    })),
    g2_typ_by_track_car_cond: [g2Entry],
    lap_time_typ_by_track_car_cond: [
      { track_canonical: 'synth', car: 'Car', condition: 'dry', lap_time_typ_s: 60.0, n_laps_used: 10 },
    ],
    outlap_typ_by_track_car_cond: [outlapEntry],
    g2_lap_time_model: {
      method: 'sector_curve', formula: 'x', default_exponent: 3.0,
      multiplier_clamp: { min: 0.4, max: 2.5 },
    },
    // Informational v5 block; the predictor must tolerate it untouched.
    heat_input: {
      form: 'q = ...', v_ref_ms: 30.0,
      geometry_by_car: { Car: { wheelbase_m: 2.5 } },
      drive_by_car: { Car: 'rwd' }, brake_by_car: { Car: { front_bias: 0.6 } },
    },
  };
}

test('schema v5: per-corner q_typ / outlap_q drive the corner prediction', () => {
  const model = new TireModel(syntheticV5Model());
  const args = {
    track: 'synth', car: 'Car', condition: 'dry', lapWithinStint: 5,
    ambientTempC: 20, cloudCoverPct: 100, targetHotPressureBar: 1.8,
  };
  const fl = predictCorner(model, { ...args, corner: 'fl' });
  const rr = predictCorner(model, { ...args, corner: 'rr' });
  // Same K and tau: only the per-corner heat input differs.
  assert.equal(fl.kKelvinPerG2, rr.kKelvinPerG2);
  assert.equal(fl.tauSec, rr.tauSec);
  assert.equal(fl.g2Typ, 1.3);
  assert.equal(rr.g2Typ, 0.7);
  assert.equal(fl.outlapG2, 0.6);
  assert.equal(rr.outlapG2, 0.2);
  assert.ok(fl.predictedHotTempC > rr.predictedHotTempC, 'FL (hotter corner) ends hotter');
  assert.ok(fl.coldPressureBar < rr.coldPressureBar);

  // The lookups themselves resolve the corner, and keep the mean without one.
  assert.equal(model.lookupG2('synth', 'Car', 'dry', 'rl').value, 1.1);
  assert.equal(model.lookupG2('synth', 'Car', 'dry').value, 1.0);
  assert.equal(model.lookupOutlap('synth', 'Car', 'dry', 'rl').g2, 0.5);
  assert.equal(model.lookupOutlap('synth', 'Car', 'dry').g2, 0.4);
  // Pooled fallbacks (condition chain exhausted) average the per-corner value.
  assert.equal(model.lookupG2('synth', 'Car', 'wet', 'fr').value, 0.9);
  assert.equal(model.lookupG2('synth', 'Car', 'wet', 'fr').source, 'fallback(dry)');

  // The pace multiplier applies to the per-corner value exactly as to g2_typ.
  const flFast = predictCorner(model, { ...args, corner: 'fl', targetLapTimeS: 55 });
  assert.equal(flFast.g2PaceSource, 'curve');
  assert.ok(Math.abs(flFast.g2Typ - 1.3 * flFast.g2Scale) < 1e-12);
  assert.ok(flFast.g2Scale > 1);
});

test('schema v5: entries without per-corner fields fall back to g2_typ / outlap_g2', () => {
  const model = new TireModel(syntheticV5Model({ withPerCorner: false }));
  const args = {
    track: 'synth', car: 'Car', condition: 'dry', lapWithinStint: 5,
    ambientTempC: 20, cloudCoverPct: 100, targetHotPressureBar: 1.8,
  };
  const fl = predictCorner(model, { ...args, corner: 'fl' });
  const rr = predictCorner(model, { ...args, corner: 'rr' });
  assert.equal(fl.g2Typ, 1.0);
  assert.equal(rr.g2Typ, 1.0);
  assert.equal(fl.outlapG2, 0.4);
  assert.equal(fl.predictedHotTempC, rr.predictedHotTempC);
  assert.equal(fl.coldPressureBar, rr.coldPressureBar);
  // Same numbers as the corner-less lookup (the pre-v5 call shape).
  assert.equal(model.lookupG2('synth', 'Car', 'dry', 'fl').value,
    model.lookupG2('synth', 'Car', 'dry').value);
  // A map missing the asked corner also keeps the mean.
  const partial = syntheticV5Model();
  partial.g2_typ_by_track_car_cond[0].q_typ_by_corner = { fl: 1.3 };
  assert.equal(new TireModel(partial).lookupG2('synth', 'Car', 'dry', 'rr').value, 1.0);
});

test('bundled artifact: corner-aware lookups match the corner-less ones when no per-corner fields', () => {
  // The committed artifact may or may not carry the v5 fields; when it does
  // not, passing a corner must be a no-op (pre-v5 numbers are preserved).
  const model = new TireModel(modelDto);
  const hasPerCorner = modelDto.g2_typ_by_track_car_cond.some((r) => r.q_typ_by_corner);
  if (hasPerCorner) return;
  for (const track of model.availableTracks) {
    for (const car of model.availableCars) {
      for (const corner of ['fl', 'fr', 'rl', 'rr']) {
        assert.equal(model.lookupG2(track, car, 'dry', corner).value,
          model.lookupG2(track, car, 'dry').value, `${track}/${car}/${corner}`);
        assert.deepEqual(model.lookupOutlap(track, car, 'dry', corner),
          model.lookupOutlap(track, car, 'dry'), `${track}/${car}/${corner} outlap`);
      }
    }
  }
});

test('available tracks and cars are sorted and non-empty', () => {
  const model = new TireModel(modelDto);
  assert.ok(model.availableTracks.length > 0);
  assert.ok(model.availableCars.length > 0);
  assert.deepEqual(model.availableTracks, [...model.availableTracks].sort());
  assert.deepEqual(model.availableCars, [...model.availableCars].sort());
});

test('condition fallback chain mirrors predict.py', () => {
  assert.deepEqual(conditionChain('dry'), ['dry']);
  assert.deepEqual(conditionChain('wet'), ['wet', 'dry']);
  assert.deepEqual(conditionChain('snow'), ['snow', 'dry']);
});

test('predictCorner accepts dry or wet only', () => {
  const model = new TireModel(modelDto);
  const args = {
    track: 'tsukuba_2000', car: 'KK-SII', lapWithinStint: 5, ambientTempC: 20,
    corner: 'fl', targetHotPressureBar: 1.8,
  };
  // 'damp' is the third state of models before 2026-12-12
  for (const condition of ['snow', 'damp', 'Damp']) {
    assert.throws(() => predictCorner(model, { ...args, condition }),
      { name: 'RangeError', message: `track_condition must be dry or wet; got '${condition}'` });
  }
  for (const condition of ['dry', 'wet', 'DRY', 'Wet']) {
    assert.ok(Number.isFinite(predictCorner(model, { ...args, condition }).coldPressureBar), condition);
  }
});

test('the conditions offered are dry and wet, an older artifact\'s damp left out', () => {
  assert.deepEqual(new TireModel(modelDto).availableConditions, ['dry', 'wet']);
  const older = structuredClone(modelDto);
  older.conditions = { ...older.conditions, values: ['dry', 'damp', 'wet'], default: 'damp' };
  const model = new TireModel(older);
  assert.deepEqual(model.availableConditions, ['dry', 'wet']);
  assert.equal(model.defaultCondition, 'dry');
});

test('unknown track/car fall back to priors and pooled values', () => {
  const model = new TireModel(modelDto);
  const k = model.lookupK('NoSuchCar', 'fl', 'dry');
  assert.equal(k.sourceBucket, '(prior)');
  assert.equal(k.valueKelvinPerG2, modelDto.priors_when_no_fit.K_kelvin_per_g2);
  assert.ok(k.fromPrior);

  const tau = model.lookupTau('NoSuchCar', 'fl', 'dry');
  assert.equal(tau.sourceBucket, '(prior)');
  assert.equal(tau.valueSeconds, modelDto.priors_when_no_fit.tau_sec_seconds);

  const g2 = model.lookupG2('no_such_track', 'NoSuchCar', 'dry');
  assert.equal(g2.source, 'global');
  const lap = model.lookupLapTime('no_such_track', 'NoSuchCar', 'dry');
  assert.equal(lap.source, 'global');
});

test('gay-lussac inversion round-trips', () => {
  // Set cold at 20 °C so the tire reads 1.8 bar gauge at 80 °C.
  const cold = gayLussacColdPressureBar(1.8, 80, 20);
  const tColdK = 20 + 273.15;
  const tHotK = 80 + 273.15;
  const hotAbs = (cold + 1.0) * (tHotK / tColdK);
  assert.ok(Math.abs(hotAbs - 1.0 - 1.8) < 1e-12);
  // Equal temperatures -> cold equals target.
  assert.ok(Math.abs(gayLussacColdPressureBar(1.8, 25, 25) - 1.8) < 1e-12);
  assert.throws(() => gayLussacColdPressureBar(1.8, -300, 20), RangeError);
});

test('t_road proxy clamps cloud cover and passes null through', () => {
  assert.equal(tRoadProxyC(20, null), 20);
  assert.equal(tRoadProxyC(20, 0), 30);   // full sun: +delta_sun_max_c
  assert.equal(tRoadProxyC(20, 100), 20); // overcast: T_air
  assert.equal(tRoadProxyC(20, 150), 20); // clamped
  assert.equal(tRoadProxyC(20, -10), 30); // clamped
});

test('effective temperature blends air and road by w_road', () => {
  assert.equal(tEffectiveC(10, 30, 0.2), 14);
  assert.throws(() => tEffectiveC(10, 30, 1.5), RangeError);
});

test('warmup curve starts at T_eff and saturates at T_eff + K*q', () => {
  const tEff = 15, k = 60, g2 = 0.7, tau = 240;
  assert.ok(Math.abs(warmupCurveC(0, tEff, k, g2, tau) - tEff) < 1e-12);
  const nearInf = warmupCurveC(tau * 50, tEff, k, g2, tau);
  assert.ok(Math.abs(nearInf - (tEff + k * g2)) < 1e-6);
  assert.throws(() => warmupCurveC(10, tEff, k, g2, 0), RangeError);
});

test('warmup curve starts at the given tire temperature and forgets it with tau', () => {
  const tEff = 15, k = 60, g2 = 0.7, tau = 240, tStart = 45;
  assert.ok(Math.abs(warmupCurveC(0, tEff, k, g2, tau, tStart) - tStart) < 1e-12);
  const asymptote = tEff + k * g2;
  const atTau = warmupCurveC(tau, tEff, k, g2, tau, tStart);
  assert.ok(Math.abs(atTau - (asymptote + (tStart - asymptote) * Math.exp(-1))) < 1e-9);
  assert.ok(Math.abs(warmupCurveC(tau * 50, tEff, k, g2, tau, tStart) - asymptote) < 1e-6);
  // null start reproduces the T_eff start.
  assert.equal(warmupCurveC(100, tEff, k, g2, tau, null), warmupCurveC(100, tEff, k, g2, tau));
});

test('current tire temp moves the predicted hot temperature by the decayed start excess', () => {
  const model = new TireModel(modelDto);
  const common = {
    track: 'tsukuba_2000', car: 'KK-SII', condition: 'dry', lapWithinStint: 5,
    ambientTempC: 15.0, cloudCoverPct: 100.0, corner: 'fl', targetHotPressureBar: 1.7,
  };
  const base = predictCorner(model, common);
  const warm = predictCorner(model, { ...common, coldTireTempC: 25.0 });
  assert.equal(base.tStartC, 15.0);
  assert.equal(warm.tStartC, 25.0);
  // The start excess decays over the out-lap segment plus the flying laps.
  const decay = Math.exp(-(base.outlapTimeS + base.tAtLapNs) / base.tauSec);
  assert.ok(Math.abs((warm.predictedHotTempC - base.predictedHotTempC) - 10 * decay) < 1e-9);
  assert.ok(warm.coldPressureBar > base.coldPressureBar);
});

test('manual-mode adjusted hot temp matches TireCornerViewModel', () => {
  // Adjustment is applied in Kelvin space, rounded to 0.1 °C.
  assert.equal(adjustedHotTempC(80, 0), 80);
  const expected = (80 + 273.15) * 1.05 - 273.15;
  assert.ok(Math.abs(adjustedHotTempC(80, 5) - roundTo(expected, 1)) < 1e-12);
});

test('manual-mode cold pressure matches known values', () => {
  // 20 °C current, 80 °C hot, 1.80 bar target — the app's default state.
  const expected = (1.8 + 1.0) * ((20 + 273.15) / (80 + 273.15)) - 1.0;
  assert.equal(cornerColdPressureBar(1.8, 80, 20), roundTo(expected, 3));
  // Non-physical temperatures guard to 0 instead of throwing.
  assert.equal(cornerColdPressureBar(1.8, -280, 20), 0);
});

test('roundTo uses banker\'s rounding like C# Math.Round', () => {
  assert.equal(roundTo(0.5, 0), 0);
  assert.equal(roundTo(1.5, 0), 2);
  assert.equal(roundTo(2.5, 0), 2);
  assert.equal(roundTo(-2.5, 0), -2);
  // Values not exactly representable round by their true double value,
  // same as .NET Core's Math.Round.
  assert.equal(roundTo(1.2345, 3), 1.234); // stored as 1.23449999…
  assert.equal(roundTo(80.05, 1), 80);     // stored as 80.04999…
  assert.equal(roundTo(80.15, 1), 80.2);   // stored as 80.15000000000000568…
});

test('interpClamped: linear inside, clamped outside', async () => {
  const { interpClamped } = await import('../js/model.js');
  const xs = [55, 60, 65];
  const ys = [1.2, 0.9, 0.6];
  assert.equal(interpClamped(60, xs, ys), 0.9);
  assert.ok(Math.abs(interpClamped(57.5, xs, ys) - 1.05) < 1e-12);
  assert.equal(interpClamped(40, xs, ys), 1.2);  // clamp low
  assert.equal(interpClamped(80, xs, ys), 0.6);  // clamp high
});

test('car aliases resolve raw names to the pooled label', () => {
  const model = new TireModel(modelDto);
  assert.equal(model.resolveCar('KK-F'), 'FJ');
  assert.equal(model.resolveCar('KK-SII'), 'FJ');
  assert.equal(model.resolveCar('FJ'), 'FJ');
  assert.equal(model.resolveCar('Inferno 86'), 'Inferno 86');
});

// A synthetic v5 model whose 'Car' pools two raw cars, RawA and RawB:
// RawA has its own dry entry at 'synth' (heat, lap time, pace curve,
// out-lap), RawB has none; the pooled car also has a wet entry (heat and
// lap time, no out-lap). Same numbers as the C# and Python tests.
function rawCarModel() {
  const dto = syntheticV5Model();
  dto.car_aliases = { RawA: 'Car', RawB: 'Car' };
  dto.g2_typ_by_track_car_cond.push({
    track_canonical: 'synth', car: 'Car', condition: 'wet', g2_typ: 0.6, n_laps_used: 10,
  });
  dto.lap_time_typ_by_track_car_cond.push({
    track_canonical: 'synth', car: 'Car', condition: 'wet', lap_time_typ_s: 65.0, n_laps_used: 10,
  });
  dto.g2_typ_by_track_raw_car_cond = [{
    track_canonical: 'synth', car: 'RawA', condition: 'dry', g2_typ: 1.2, n_laps_used: 4,
    g2_vs_lap_time: { lap_time_s: [50, 70], g2: [2.0, 1.0], n_laps: 4 },
  }];
  dto.lap_time_typ_by_track_raw_car_cond = [
    { track_canonical: 'synth', car: 'RawA', condition: 'dry', lap_time_typ_s: 58.0, n_laps_used: 4 },
  ];
  dto.outlap_typ_by_track_raw_car_cond = [{
    track_canonical: 'synth', car: 'RawA', condition: 'dry',
    outlap_moving_s: 80, outlap_g2: 0.5, n_laps_used: 2,
  }];
  return dto;
}

test('raw-car entries: a raw car reads its own entry and the pooled constants', () => {
  const model = new TireModel(rawCarModel());
  const args = {
    track: 'synth', condition: 'dry', lapWithinStint: 5, ambientTempC: 20,
    cloudCoverPct: 100, targetHotPressureBar: 1.8, corner: 'fl', targetLapTimeS: 60,
  };
  const own = predictCorner(model, { ...args, car: 'RawA' });
  const pooled = predictCorner(model, { ...args, car: 'Car' });
  // its own heat along its own curve, anchored at its own lap time (1.6 at 58 s)
  assert.ok(Math.abs(own.g2Typ - 1.2 * 1.5 / 1.6) < 1e-12);
  assert.equal(own.lapTimeTypS, 58.0);
  assert.equal(own.g2PaceSource, 'curve');
  assert.equal(own.outlapTimeS, 80);
  assert.equal(own.outlapG2, 0.5);
  assert.equal(pooled.lapTimeTypS, 60.0);
  assert.equal(pooled.outlapTimeS, 90);
  // the constants are the pooled car's whichever name is given
  assert.equal(own.kSourceBucket, pooled.kSourceBucket);
  assert.equal(own.kKelvinPerG2, pooled.kKelvinPerG2);
  assert.equal(own.tauSec, pooled.tauSec);
  // a raw car without its own entry reads the pooled one
  assert.deepEqual(predictCorner(model, { ...args, car: 'RawB' }), pooled);
  // the condition chain comes first: RawA's wet is the pooled wet entry
  // (wet's exact step), not its own dry one
  const wet = predictCorner(model, { ...args, car: 'RawA', condition: 'wet' });
  const pooledWet = predictCorner(model, { ...args, car: 'Car', condition: 'wet' });
  assert.equal(wet.lapTimeTypS, 65.0);
  assert.equal(wet.lapTimeTypS, pooledWet.lapTimeTypS);
  assert.equal(wet.g2Typ, pooledWet.g2Typ);
  // ... and each table walks the chain alone: no wet out-lap anywhere, so
  // the dry step reads RawA's own out-lap before the pooled one
  assert.equal(wet.outlapSource, 'fallback(dry)');
  assert.equal(wet.outlapTimeS, 80);
  assert.equal(pooledWet.outlapTimeS, 90);
});

test('raw-car entries: without the tables a raw car is its pooled car, and track fallbacks read pooled rows', () => {
  const dto = rawCarModel();
  const bare = { ...dto };
  delete bare.g2_typ_by_track_raw_car_cond;
  delete bare.lap_time_typ_by_track_raw_car_cond;
  delete bare.outlap_typ_by_track_raw_car_cond;
  const withRaw = new TireModel(dto);
  const without = new TireModel(bare);
  const args = {
    track: 'synth', condition: 'wet', lapWithinStint: 3, ambientTempC: 15,
    cloudCoverPct: 50, targetHotPressureBar: 1.8, corner: 'rr', targetLapTimeS: 55,
  };
  assert.deepEqual(predictCorner(without, { ...args, car: 'RawA' }),
    predictCorner(without, { ...args, car: 'Car' }));
  // a car with no entry at the track averages the pooled rows only
  assert.deepEqual(withRaw.lookupG2('synth', 'Nobody', 'dry'), without.lookupG2('synth', 'Nobody', 'dry'));
  assert.equal(withRaw.lookupLapTime('synth', 'Nobody', 'dry').source, 'track_pooled');
});

// The committed artifact with its raw-car rows taken out: a pooled-only
// artifact, as every one before #383's retrain was.
function pooledOnly() {
  const dto = structuredClone(modelDto);
  dto.g2_typ_by_track_raw_car_cond = [];
  dto.lap_time_typ_by_track_raw_car_cond = [];
  dto.outlap_typ_by_track_raw_car_cond = [];
  return dto;
}

// The committed artifact with a KK-SII entry of its own at Tsukuba (dry):
// the pooled FJ row's heat x 0.8 and lap time + 1 s.
function withKKSIIEntry() {
  const dto = structuredClone(modelDto);
  const pick = (rows) => rows.find(
    (r) => r.track_canonical === 'tsukuba_2000' && r.car === 'FJ' && r.condition === 'dry');
  const g2 = structuredClone(pick(dto.g2_typ_by_track_car_cond));
  g2.car = 'KK-SII';
  g2.g2_typ *= 0.8;
  if (g2.q_typ_by_corner) for (const c of Object.keys(g2.q_typ_by_corner)) g2.q_typ_by_corner[c] *= 0.8;
  const lap = { ...pick(dto.lap_time_typ_by_track_car_cond), car: 'KK-SII' };
  lap.lap_time_typ_s += 1.0;
  dto.g2_typ_by_track_raw_car_cond = [g2];
  dto.lap_time_typ_by_track_raw_car_cond = [lap];
  dto.outlap_typ_by_track_raw_car_cond = [];
  return dto;
}

test('picker: raw cars replace their pooled car only when the artifact has raw-car rows', () => {
  // the committed artifact lists the raw cars exactly when it has raw-car rows
  const committed = new TireModel(modelDto);
  const hasRaw = (modelDto.g2_typ_by_track_raw_car_cond ?? []).length > 0;
  assert.equal(committed.availableCars.includes('FJ'), !hasRaw);
  const today = new TireModel(pooledOnly());
  assert.deepEqual(today.availableCars, today.fittedCars);
  assert.ok(today.availableCars.includes('FJ'));
  // a raw name saved before pooling still lands on its pooled car
  assert.equal(today.selectableCar('KK-SII'), 'FJ');
  assert.equal(today.selectableCar('FJ'), 'FJ');

  const split = new TireModel(withKKSIIEntry());
  assert.deepEqual(split.availableCars, ['Inferno 86', 'KK-F', 'KK-F-V2', 'KK-SII']);
  assert.deepEqual(split.fittedCars, today.fittedCars);
  // a saved raw name is kept; a saved FJ keeps working; unknown cars are not
  assert.equal(split.selectableCar('KK-SII'), 'KK-SII');
  assert.equal(split.selectableCar('KK-F-V2'), 'KK-F-V2');
  assert.equal(split.selectableCar('FJ'), 'FJ');
  assert.equal(split.selectableCar('Nobody'), null);
  // the constants and the prefills resolve a raw name to the pooled car
  assert.deepEqual(split.availableCompounds('KK-F'), split.availableCompounds('FJ'));
  assert.deepEqual(split.lookupCornerDefaults('KK-SII', 'fl', 'dry'),
    split.lookupCornerDefaults('FJ', 'fl', 'dry'));
  assert.deepEqual(split.lookupTargetHotPressure('KK-SII', 'DRY'),
    split.lookupTargetHotPressure('FJ', 'DRY'));
  assert.deepEqual(split.lookupK('KK-SII', 'fl', 'dry'), split.lookupK('FJ', 'fl', 'dry'));
});

test('a saved KK-SII predicts from its own rows when the artifact has them', () => {
  const args = {
    track: 'tsukuba_2000', condition: 'dry', lapWithinStint: 5, ambientTempC: 18,
    cloudCoverPct: 50, targetHotPressureBar: 1.7, corner: 'fl',
  };
  const today = new TireModel(pooledOnly());
  const split = new TireModel(withKKSIIEntry());
  const kksii = predictCorner(split, { ...args, car: split.selectableCar('KK-SII') });
  const fj = predictCorner(split, { ...args, car: 'FJ' });
  // today the KK-SII is the FJ, exactly
  assert.deepEqual(predictCorner(today, { ...args, car: 'KK-SII' }), predictCorner(today, { ...args, car: 'FJ' }));
  assert.deepEqual(fj, predictCorner(today, { ...args, car: 'FJ' }));
  // with its own rows it reads them, on the FJ's constants
  assert.equal(kksii.lapTimeTypS, fj.lapTimeTypS + 1.0);
  assert.ok(Math.abs(kksii.g2Typ - 0.8 * fj.g2Typ) < 1e-12);
  assert.equal(kksii.kKelvinPerG2, fj.kKelvinPerG2);
  assert.equal(kksii.tauSec, fj.tauSec);
  assert.ok(kksii.coldPressureBar > fj.coldPressureBar, 'less heat, a higher cold pressure');
  // the KK-F has no row of its own there and reads the FJ's
  assert.deepEqual(predictCorner(split, { ...args, car: 'KK-F' }), fj);
});

// rawCarModel with RawA's dry entry simulated (the cutover's rows, schema
// §9: beside the logged ones, which stay): 14 knots from 50 s to 76 s,
// supported from 54 s to 70 s, at a fed-use lap time of 57 s; its out-lap
// stays logged (the served arm where the cell has logged laps). The pooled
// car's rows stay logged.
const SIM_KNOTS = Array.from({ length: 14 }, (_, i) => 50 + 2 * i);
const SIM_TYP = 57;
const simSeries = (k) => SIM_KNOTS.map((_, i) => k / (1 + 0.07 * i));
function simModel({ support = { lap_time_min_s: 54, lap_time_max_s: 70 }, simFirst = false } = {}) {
  const dto = rawCarModel();
  const byCorner = { fl: simSeries(2.6), fr: simSeries(1.9), rl: simSeries(2.3), rr: simSeries(1.7) };
  const curve = {
    lap_time_s: SIM_KNOTS, n_laps: 0, method: 'sim',
    g2: SIM_KNOTS.map((_, i) => (byCorner.fl[i] + byCorner.fr[i] + byCorner.rl[i] + byCorner.rr[i]) / 4),
    g2_by_corner: byCorner,
  };
  if (support) curve.support = support;
  const heat = {
    track_canonical: 'synth', car: 'RawA', condition: 'dry', source: 'sim',
    g2_typ: 2.0, n_laps_used: 0, q_typ_by_corner: { fl: 2.3, fr: 1.7, rl: 2.0, rr: 1.5 },
    g2_vs_lap_time: curve,
  };
  const lap = {
    track_canonical: 'synth', car: 'RawA', condition: 'dry', source: 'sim',
    lap_time_typ_s: SIM_TYP, n_laps_used: 0,
  };
  const beside = (rows, row) => (simFirst ? [row, ...rows] : [...rows, row]);
  dto.g2_typ_by_track_raw_car_cond = beside(dto.g2_typ_by_track_raw_car_cond, heat);
  dto.lap_time_typ_by_track_raw_car_cond = beside(dto.lap_time_typ_by_track_raw_car_cond, lap);
  return dto;
}

const linear = (x, xs, ys) => {
  const i = xs.findIndex((v) => v >= x);
  return ys[i - 1] + (x - xs[i - 1]) / (xs[i] - xs[i - 1]) * (ys[i] - ys[i - 1]);
};

const SIM_ARGS = {
  track: 'synth', condition: 'dry', lapWithinStint: 5, ambientTempC: 20,
  cloudCoverPct: 100, targetHotPressureBar: 1.8, corner: 'fl', car: 'RawA',
};

test('simulated entries: provenance, the knots read linearly, the pace flag', () => {
  const model = new TireModel(simModel());
  const args = SIM_ARGS;
  const p = predictCorner(model, { ...args, targetLapTimeS: 61 });
  assert.equal(p.heatProvenance, 'sim');
  assert.equal(p.lapTimeProvenance, 'sim');
  assert.equal(p.outlapProvenance, 'logged');
  assert.equal(p.usesSimulation, true);
  assert.equal(p.paceStatus, 'ok');
  // the fed-use lap time is the prefill, and the 14 knots are read linearly
  assert.equal(model.lookupLapTime('synth', 'RawA', 'dry').valueSeconds, SIM_TYP);
  const fl = simSeries(2.6);
  assert.ok(Math.abs(p.g2Typ - 2.3 * linear(61, SIM_KNOTS, fl) / linear(SIM_TYP, SIM_KNOTS, fl)) < 1e-12);
  // no target: the typical lap time's status
  assert.equal(predictCorner(model, args).paceStatus, 'ok');
  // outside the logged pace, either side, or past the slowest knot: answered, flagged
  for (const t of [52, 71, 80]) {
    const q = predictCorner(model, { ...args, targetLapTimeS: t });
    assert.equal(q.paceStatus, 'outside_support', `${t} s`);
    assert.ok(Number.isFinite(q.coldPressureBar));
  }
  // faster than the fastest knot: answered at it (the clamp), flagged
  const fast = predictCorner(model, { ...args, targetLapTimeS: 47 });
  assert.equal(fast.paceStatus, 'no_solution');
  assert.ok(Math.abs(fast.g2Scale - fl[0] / linear(SIM_TYP, SIM_KNOTS, fl)) < 1e-12);
  assert.equal(fast.tAtLapNs, 5 * 47);
  // a sim curve without its support is outside it
  const bare = new TireModel(simModel({ support: null }));
  assert.equal(predictCorner(bare, { ...args, targetLapTimeS: 61 }).paceStatus, 'outside_support');
  // no out-lap asked for: none read
  assert.equal(predictCorner(model, { ...args, includeOutlap: false }).outlapProvenance, null);
});

test('simulated entries: a sim row answers its exact condition only, whatever its place in the table', () => {
  const today = new TireModel(rawCarModel());
  const args = { ...SIM_ARGS, targetLapTimeS: 61 };
  for (const simFirst of [false, true]) {
    const model = new TireModel(simModel({ simFirst }));
    assert.equal(predictCorner(model, args).heatProvenance, 'sim', `simFirst=${simFirst}`);
    assert.equal(model.lookupLapTime('synth', 'RawA', 'dry').valueSeconds, SIM_TYP);
  }
  // with the pooled wet rows gone, RawA's wet falls back to its own dry
  // rows: the logged ones, as today, not the simulated one beside them
  const strip = (dto) => {
    dto.g2_typ_by_track_car_cond = dto.g2_typ_by_track_car_cond.filter((r) => r.condition !== 'wet');
    dto.lap_time_typ_by_track_car_cond = dto.lap_time_typ_by_track_car_cond.filter((r) => r.condition !== 'wet');
    return dto;
  };
  const todayDry = new TireModel(strip(rawCarModel()));
  const sim = new TireModel(strip(simModel()));
  const p = predictCorner(sim, { ...args, condition: 'wet' });
  assert.deepEqual(p, predictCorner(todayDry, { ...args, condition: 'wet' }));
  assert.equal(p.g2PaceSource, 'curve');
  assert.equal(p.usesSimulation, false);
  assert.equal(sim.lookupG2('synth', 'RawA', 'wet').source, 'fallback(dry)');
  // and with the pooled wet rows, as today: the pooled wet entry
  assert.deepEqual(predictCorner(new TireModel(simModel()), { ...args, condition: 'wet' }),
    predictCorner(today, { ...args, condition: 'wet' }));
  // a saved pooled car reads the pooled logged rows, as today
  for (const condition of ['dry', 'wet']) {
    assert.deepEqual(predictCorner(new TireModel(simModel()), { ...args, car: 'Car', condition }),
      predictCorner(today, { ...args, car: 'Car', condition }), condition);
  }

  // the exact step's order is raw sim, raw logged, pooled sim, pooled
  // logged: a pooled sim row does not beat the raw car's own logged row ...
  const pooledSim = simModel();
  pooledSim.g2_typ_by_track_raw_car_cond = pooledSim.g2_typ_by_track_raw_car_cond
    .filter((r) => r.source !== 'sim');
  const simRow = simModel().g2_typ_by_track_raw_car_cond.find((r) => r.source === 'sim');
  pooledSim.g2_typ_by_track_car_cond.unshift({ ...simRow, car: 'Car' });
  const ordered = new TireModel(pooledSim);
  assert.equal(ordered.entryRow('g2_typ_by_track_car_cond', 'synth', 'RawA', 'dry').source, undefined);
  assert.equal(ordered.entryRow('g2_typ_by_track_car_cond', 'synth', 'RawA', 'dry').g2_typ, 1.2);
  // ... and a raw car with no row of its own reads the pooled sim row first
  assert.equal(ordered.entryRow('g2_typ_by_track_car_cond', 'synth', 'RawB', 'dry').source, 'sim');
  assert.equal(ordered.entryRow('g2_typ_by_track_car_cond', 'synth', 'RawB', 'dry', { exact: false }).g2_typ, 1.0);
});

test('simulated entries: logged rows carry no attribution and no flag, averages read logged rows only', () => {
  const dto = simModel();
  const model = new TireModel(dto);
  const args = { ...SIM_ARGS, corner: 'rr', targetLapTimeS: 61 };
  for (const car of ['Car', 'RawB']) {
    const p = predictCorner(model, { ...args, car });
    assert.deepEqual(
      [p.heatProvenance, p.lapTimeProvenance, p.outlapProvenance, p.usesSimulation, p.paceStatus],
      ['logged', 'logged', 'logged', false, null], car);
  }
  // a simulated out-lap alone carries the attribution
  const out = rawCarModel();
  out.outlap_typ_by_track_raw_car_cond.push({
    ...out.outlap_typ_by_track_raw_car_cond[0], source: 'sim', outlap_moving_s: 70,
  });
  const o = predictCorner(new TireModel(out), args);
  assert.deepEqual([o.heatProvenance, o.outlapProvenance, o.outlapTimeS, o.usesSimulation, o.paceStatus],
    ['logged', 'sim', 70, true, null]);
  // an averaged fallback reads logged rows only (the lead's ruling of
  // 2026-11-27): the simulated wet row is not counted ...
  const before = new TireModel(dto).lookupG2('synth', 'Nobody', 'dry', 'rr');
  assert.equal(before.value, (0.7 + 0.6) / 2);
  dto.g2_typ_by_track_car_cond[1].source = 'sim';
  const pooled = new TireModel(dto);
  const nobody = predictCorner(pooled, { ...args, car: 'Nobody' });
  assert.deepEqual(pooled.lookupG2('synth', 'Nobody', 'dry', 'rr'),
    { value: 0.7, nLapsUsed: 10, source: 'track_pooled' });
  assert.equal(nobody.heatProvenance, 'logged');
  assert.equal(nobody.paceStatus, null);
  // ... a car whose rows at the track are all simulated skips to the
  // track's logged rows, and a track with none to the global logged mean
  const onlySim = structuredClone(dto);
  onlySim.g2_typ_by_track_car_cond = onlySim.g2_typ_by_track_car_cond.filter((r) => r.condition !== 'dry');
  onlySim.g2_typ_by_track_car_cond.push({
    track_canonical: 'other', car: 'Car', condition: 'dry', g2_typ: 0.5, n_laps_used: 3,
  });
  const skip = new TireModel(onlySim);
  assert.deepEqual(skip.lookupG2('synth', 'Car', 'dry'), { value: 0.5, nLapsUsed: 0, source: 'global' });
  assert.deepEqual(skip.lookupG2('synth', 'Nobody', 'dry'), { value: 0.5, nLapsUsed: 0, source: 'global' });
  for (const r of onlySim.lap_time_typ_by_track_car_cond) r.source = 'sim';
  assert.deepEqual(new TireModel(onlySim).lookupLapTime('synth', 'Nobody', 'dry'),
    { valueSeconds: 90.0, nLapsUsed: 0, source: 'global' });
});

test('a track only a raw car\'s rows cover is offered', () => {
  const dto = simModel();
  assert.deepEqual(new TireModel(dto).availableTracks, ['synth']);
  dto.g2_typ_by_track_raw_car_cond.push({
    ...dto.g2_typ_by_track_raw_car_cond.find((r) => r.source === 'sim'), track_canonical: 'simonly',
  });
  const model = new TireModel(dto);
  assert.deepEqual(model.availableTracks, ['simonly', 'synth']);
  const p = predictCorner(model, {
    track: 'simonly', car: 'RawA', condition: 'dry', lapWithinStint: 5, ambientTempC: 20,
    targetHotPressureBar: 1.8, corner: 'fl',
  });
  assert.equal(p.heatProvenance, 'sim');
  assert.equal(p.g2Typ, 2.3);
});

// The bundled artifact as it was before the cutover: its simulated rows
// and the cutover's blocks taken out, and no row carrying a `source`.
function withoutSimulation(dto) {
  const out = structuredClone(dto);
  for (const [name, rows] of Object.entries(out)) {
    if (!name.endsWith('_cond') || !Array.isArray(rows)) continue;
    out[name] = rows.filter((r) => r.source !== 'sim').map(({ source, ...r }) => r);
  }
  delete out.simulation;
  delete out.entry_coverage;
  return out;
}

test('an artifact without source flags reads as logged everywhere', () => {
  const model = new TireModel(withoutSimulation(modelDto));
  for (const track of model.availableTracks) {
    for (const car of model.availableCars) {
      for (const condition of model.availableConditions) {
        const p = predictCorner(model, {
          track, car, condition, lapWithinStint: 5, ambientTempC: 18,
          targetHotPressureBar: 1.7, corner: 'fl',
        });
        assert.equal(p.usesSimulation, false, `${track}/${car}/${condition}`);
        assert.equal(p.paceStatus, null, `${track}/${car}/${condition}`);
      }
    }
  }
});

test('the bundled artifact\'s logged cells read as they would without the simulated rows', () => {
  // the simulated rows sit beside the logged ones and answer only their own
  // cell: wherever the bundled artifact answers from logged rows, it is the
  // artifact without them, to the last field (schema §9)
  const bundled = new TireModel(modelDto);
  const legacy = new TireModel(withoutSimulation(modelDto));
  for (const track of bundled.availableTracks) {
    for (const car of bundled.availableCars) {
      for (const condition of bundled.availableConditions) {
        const args = {
          track, car, condition, lapWithinStint: 5, ambientTempC: 18,
          targetHotPressureBar: 1.7, corner: 'rl',
        };
        const p = predictCorner(bundled, args);
        if (p.usesSimulation) continue;
        if (!legacy.availableTracks.includes(track)) continue;
        assert.deepEqual(p, predictCorner(legacy, args), `${track}/${car}/${condition}`);
      }
    }
  }
});

// The kind of row a lookup answers a cell with, as the artifact's
// entry_coverage states it (sim_entries.answer): the first row the
// condition chain finds ('sim' / 'logged'; a curve-less one is 'none' for
// the curve), else 'averaged' (a track or global mean), else 'none'.
function answerKind(model, table, cell, { globalStep, curve = false }) {
  const { rows, source } = model.answeringRows(
    table, cell.track_canonical, cell.car, cell.condition, { globalStep });
  if (rows.length === 0) return 'none';
  if (['track_car_pooled', 'track_pooled', 'global'].includes(source)) return 'averaged';
  if (curve && !rows[0].g2_vs_lap_time) return 'none';
  return rows[0].source ?? 'logged';
}

test('the bundled artifact\'s entry_coverage is what the lookups answer', (t) => {
  const cells = modelDto.entry_coverage;
  if (!cells) { t.skip('the bundled artifact has no entry_coverage'); return; }
  const model = new TireModel(modelDto);
  const offered = new Set();
  for (const track of model.availableTracks) {
    for (const car of model.availableCars) {
      for (const condition of model.availableConditions) offered.add(`${track}|${car}|${condition}`);
    }
  }
  assert.deepEqual(new Set(cells.map((c) => `${c.track_canonical}|${c.car}|${c.condition}`)), offered);
  for (const cell of cells) {
    const label = `${cell.track_canonical}/${cell.car}/${cell.condition}`;
    assert.equal(answerKind(model, 'g2_typ_by_track_car_cond', cell, { globalStep: true }), cell.heat, `${label}: heat`);
    assert.equal(answerKind(model, 'g2_typ_by_track_car_cond', cell, { globalStep: true, curve: true }),
      cell.curve, `${label}: curve`);
    assert.equal(answerKind(model, 'lap_time_typ_by_track_car_cond', cell, { globalStep: false }),
      cell.lap_time, `${label}: lap time`);
    assert.equal(answerKind(model, 'outlap_typ_by_track_car_cond', cell, { globalStep: false }),
      cell.outlap, `${label}: out-lap`);
    const p = predictCorner(model, {
      track: cell.track_canonical, car: cell.car, condition: cell.condition, lapWithinStint: 5,
      ambientTempC: 18, targetHotPressureBar: 1.7, corner: 'fl',
    });
    assert.equal(p.usesSimulation, [cell.heat, cell.lap_time, cell.outlap].includes('sim'), `${label}: attribution`);
  }
});

test('the artifact\'s GSI attribution is the UI string', (t) => {
  const attribution = modelDto.simulation?.attribution;
  if (!attribution) { t.skip('the bundled artifact has no simulation block'); return; }
  const strings = readJson('../../Core/Localization/strings.json');
  for (const lang of ['en', 'ja']) assert.equal(strings[lang].GsiAttribution, attribution[lang], lang);
});

test('a saved pooled car is flagged for the hint only where its raw cars are offered', () => {
  assert.equal(new TireModel(pooledOnly()).isPooledSelection('FJ'), false);
  const split = new TireModel(withKKSIIEntry());
  assert.equal(split.isPooledSelection('FJ'), true);
  assert.equal(split.isPooledSelection('KK-SII'), false);
  assert.equal(split.isPooledSelection('Inferno 86'), false);
  assert.equal(split.isPooledSelection(null), false);
});

test('g2PaceScale: curve ratio anchored at typical, exponent fallback, clamps', () => {
  const model = new TireModel(modelDto);
  const track = model.availableTracks.find(
    (t) => model.lookupG2PaceCurve(t, 'FJ', 'dry') !== null);
  assert.ok(track, 'expected at least one curve-covered FJ bucket');
  const lapTyp = model.lookupLapTime(track, 'FJ', 'dry').valueSeconds;
  const atTyp = model.g2PaceScale(track, 'FJ', 'dry', lapTyp, lapTyp);
  assert.equal(atTyp.source, 'curve');
  assert.ok(Math.abs(atTyp.scale - 1.0) < 1e-12);
  const faster = model.g2PaceScale(track, 'FJ', 'dry', lapTyp, lapTyp * 0.95);
  assert.ok(faster.scale > 1.0);
  // Per-corner series: each corner anchors at 1 and the simulated lap
  // heats the corners differently; the mean series is the fallback.
  for (const c of ['fl', 'fr', 'rl', 'rr']) {
    const at = model.g2PaceScale(track, 'FJ', 'dry', lapTyp, lapTyp, c);
    assert.ok(Math.abs(at.scale - 1.0) < 1e-12, `${c} anchored`);
    assert.ok(model.g2PaceScale(track, 'FJ', 'dry', lapTyp, lapTyp * 0.95, c).scale > 1.0);
  }
  const perCorner = ['fl', 'fr', 'rl', 'rr'].map(
    (c) => model.g2PaceScale(track, 'FJ', 'dry', lapTyp, lapTyp * 0.9, c).scale);
  assert.ok(new Set(perCorner.map((v) => v.toFixed(6))).size > 1, 'corners differ');
  const synth = new TireModel(syntheticV5Model());
  synth.dto.g2_typ_by_track_car_cond[0].g2_vs_lap_time.g2_by_corner = { fl: [2.0, 1.0, 0.5] };
  assert.ok(Math.abs(synth.g2PaceScale('synth', 'Car', 'dry', 60, 50, 'fl').scale - 2.0) < 1e-12);
  assert.ok(Math.abs(synth.g2PaceScale('synth', 'Car', 'dry', 60, 50, 'fr').scale - 1.4) < 1e-12);
  // Unknown bucket -> exponent fallback, extreme target hits the clamp
  const fb = model.g2PaceScale('no_such_track', 'NoSuchCar', 'dry', 100, 10);
  assert.equal(fb.source, 'exponent');
  assert.equal(fb.scale, modelDto.g2_lap_time_model.multiplier_clamp.max);
});

test('target lap time drives time-on-track and rejects non-positive values', () => {
  const model = new TireModel(modelDto);
  const args = {
    track: model.availableTracks[0], car: model.availableCars[0],
    condition: 'dry', lapWithinStint: 5, ambientTempC: 20,
    corner: 'fl', targetHotPressureBar: 1.8,
  };
  const withTarget = predictCorner(model, { ...args, targetLapTimeS: 61.5 });
  assert.ok(Math.abs(withTarget.tAtLapNs - 5 * 61.5) < 1e-9);
  const without = predictCorner(model, args);
  assert.equal(without.g2Scale, 1.0);
  assert.equal(without.g2PaceSource, null);
  assert.throws(() => predictCorner(model, { ...args, targetLapTimeS: 0 }), RangeError);
});

test('compound K overrides pooled K per axle', () => {
  const model = new TireModel(modelDto);
  const compounds = model.availableCompounds('Inferno 86');
  assert.ok(compounds.includes('A052') && compounds.includes('RE-71RS'));
  const args = {
    track: 'sodegaura', car: 'Inferno 86', condition: 'dry',
    lapWithinStint: 5, ambientTempC: 22, corner: 'rr', targetHotPressureBar: 1.9,
  };
  const pooled = predictCorner(model, args);
  const a052 = predictCorner(model, { ...args, compound: 'A052' });
  const rs71 = predictCorner(model, { ...args, compound: 'RE-71RS' });
  assert.notEqual(a052.kKelvinPerG2, pooled.kKelvinPerG2);
  assert.notEqual(rs71.kKelvinPerG2, pooled.kKelvinPerG2);
  // One tire on all four corners: a front corner moves too.
  const front = predictCorner(model, { ...args, corner: 'fl', compound: 'A052' });
  assert.notEqual(front.kKelvinPerG2, predictCorner(model, { ...args, corner: 'fl' }).kKelvinPerG2);
  // Unknown compound falls back to pooled.
  const unknown = predictCorner(model, { ...args, compound: 'SLICKS9000' });
  assert.equal(unknown.kKelvinPerG2, pooled.kKelvinPerG2);
});

test('compound K in the wet: the compound\'s own, else the car\'s wet K times the multiplier, else its dry K', () => {
  const model = new TireModel(modelDto);
  const carWet = model.lookupK('Inferno 86', 'fl', 'wet');
  const m = model.compoundMultiplier('Inferno 86', 'A050');
  assert.notEqual(m, 1);
  // A050 has no wet K: the car's wet K times its multiplier, not its dry K.
  const a050 = model.lookupCompoundK('Inferno 86', 'A050', 'fl', 'wet');
  assert.equal(a050.valueKelvinPerG2, carWet.valueKelvinPerG2 * m);
  assert.equal(a050.sourceBucket, `(Inferno 86, A050, fl, wet, ${CAR_K_X_MULTIPLIER})`);
  assert.equal(a050.stderrKelvinPerG2, carWet.stderrKelvinPerG2);
  assert.equal(a050.nSamples, carWet.nSamples);
  assert.equal(a050.fromPrior, false);
  // The compound's own wet K still wins; the dry is unchanged.
  assert.equal(model.lookupCompoundK('Inferno 86', 'A052', 'fl', 'wet').sourceBucket,
    '(Inferno 86, A052, fl, wet)');
  assert.equal(model.lookupCompoundK('Inferno 86', 'A050', 'fl', 'dry').sourceBucket,
    '(Inferno 86, A050, fl, dry)');
  // A raw FJ car reads the pooled FJ's constants.
  assert.deepEqual(model.lookupCompoundK('KK-SII', 'DRY', 'rl', 'wet'),
    model.lookupCompoundK('FJ', 'DRY', 'rl', 'wet'));
  assert.equal(model.lookupCompoundK('KK-SII', 'DRY', 'rl', 'wet').sourceBucket,
    `(FJ, DRY, rl, wet, ${CAR_K_X_MULTIPLIER})`);

  // No multiplier in the artifact: 1.
  const bare = new TireModel({ ...modelDto, K_compound_multipliers: undefined });
  assert.equal(bare.lookupCompoundK('Inferno 86', 'A050', 'fl', 'wet').valueKelvinPerG2,
    carWet.valueKelvinPerG2);
  // The car's wet K from a prior, or none: the compound's dry K.
  const a050Dry = model.lookupCompoundK('Inferno 86', 'A050', 'fl', 'dry');
  const prior = new TireModel({
    ...modelDto,
    K_buckets: modelDto.K_buckets.map((b) => (
      b.key.condition === 'wet' ? { ...b, from_prior: true } : b)),
  });
  assert.deepEqual(prior.lookupCompoundK('Inferno 86', 'A050', 'fl', 'wet'), a050Dry);
  const noWet = new TireModel({
    ...modelDto, K_buckets: modelDto.K_buckets.filter((b) => b.key.condition !== 'wet'),
  });
  assert.deepEqual(noWet.lookupCompoundK('Inferno 86', 'A050', 'fl', 'wet'), a050Dry);

  // The prediction carries it on every corner.
  const args = {
    track: 'tsukuba_2000', car: 'Inferno 86', condition: 'wet',
    lapWithinStint: 10, ambientTempC: 15, targetHotPressureBar: 1.7, compound: 'A050',
  };
  for (const corner of ['fl', 'fr', 'rl', 'rr']) {
    const p = predictCorner(model, { ...args, corner });
    assert.ok(p.kSourceBucket.endsWith(`, wet, ${CAR_K_X_MULTIPLIER})`));
  }
});

test('corner defaults: per-car steady-state medians with condition fallback', () => {
  const model = new TireModel(modelDto);
  const kk = model.lookupCornerDefaults('FJ', 'fl', 'dry');
  const inferno = model.lookupCornerDefaults('Inferno 86', 'fl', 'dry');
  assert.ok(kk && inferno, 'both cars carry dry FL defaults');
  assert.ok(kk.hotTempC > 20 && kk.hotTempC < 100);
  assert.ok(kk.hotPressureBar > 1.0 && kk.hotPressureBar < 3.0);
  assert.equal(kk.source, 'exact');
  // Wet FJ data exists: its own bucket, not the dry one.
  const wet = model.lookupCornerDefaults('FJ', 'fl', 'wet');
  assert.equal(wet.source, 'exact');
  assert.notEqual(wet.hotTempC, kk.hotTempC);
  // Inferno has no wet laps: the condition chain falls back toward dry.
  const infernoWet = model.lookupCornerDefaults('Inferno 86', 'fl', 'wet');
  // Inferno wet crossed the 5-lap minimum (6 laps), so it may now be exact.
  assert.ok(infernoWet && (infernoWet.source === 'exact' || infernoWet.source.startsWith('fallback(')));
  // Unknown car -> null (caller keeps its static defaults).
  assert.equal(model.lookupCornerDefaults('NoSuchCar', 'fl', 'dry'), null);
});

test('target hot pressure: team table per (car, compound), null otherwise', () => {
  const model = new TireModel(modelDto);
  assert.equal(model.lookupTargetHotPressure('FJ', 'DRY').targetHotPressureBar, 1.5);
  assert.equal(model.lookupTargetHotPressure('FJ', 'WET').targetHotPressureBar, 1.7);
  assert.equal(model.lookupTargetHotPressure('Inferno 86', 'A052').targetHotPressureBar, 1.8);
  assert.equal(model.lookupTargetHotPressure('Inferno 86', 'RE-71RS').targetHotPressureBar, 2.0);
  assert.equal(model.lookupTargetHotPressure('Inferno 86', 'A050').targetHotPressureBar, 1.5);
  assert.equal(model.lookupTargetHotPressure('Inferno 86', 'NS-2R'), null);
  assert.equal(model.lookupTargetHotPressure('FJ', null), null);
  // An artifact without the table keeps the caller on the measured median.
  const bare = new TireModel({ ...modelDto, target_hot_pressure_by_car_compound: undefined });
  assert.equal(bare.lookupTargetHotPressure('FJ', 'DRY'), null);
});

test('dataThrough prefers the local time, then the date, then the fit date', () => {
  const model = new TireModel(modelDto);
  assert.equal(model.dataThrough, modelDto.data_through_local);
  assert.match(model.dataThrough, /^\d{4}-\d{2}-\d{2} \d{2}:\d{2} /);
  const dateOnly = new TireModel({ ...modelDto, data_through_local: undefined });
  assert.equal(dateOnly.dataThrough, modelDto.data_through_date);
  const legacy = new TireModel({ ...modelDto, data_through_local: undefined, data_through_date: undefined });
  assert.equal(legacy.dataThrough, modelDto.fit_at_utc.slice(0, 10));
  const bare = new TireModel({ ...legacy.dto, fit_at_utc: undefined });
  assert.equal(bare.dataThrough, null);
});

test('stint trajectory: starts at the cold set point, hits the target at lap N, keeps rising', () => {
  const model = new TireModel(modelDto);
  const inputs = {
    track: model.availableTracks[0], car: model.availableCars[0], condition: 'dry',
    lapWithinStint: 5, ambientTempC: 20, cloudCoverPct: 50, corner: 'fl',
    targetHotPressureBar: 1.8, coldTireTempC: 20,
  };
  const traj = predictCornerTrajectory(model, inputs);
  const p = traj.prediction;
  assert.equal(traj.lapTimeS, p.lapTimeTypS);
  assert.equal(traj.lapEndsS.length, 26); // out-lap end + 25 flying laps (5 × target, min 10)
  assert.ok(Math.abs(traj.lapEndsS[0] - traj.outlapS) < 1e-9);
  assert.ok(Math.abs(traj.targetTimeS - (traj.outlapS + 5 * traj.lapTimeS)) < 1e-9);
  // Starts at the recommended cold pressure at the typed tire temperature.
  assert.equal(traj.points[0].t, 0);
  assert.ok(Math.abs(traj.points[0].pressureBar - p.coldPressureBar) < 1e-9);
  assert.ok(Math.abs(traj.points[0].tempC - p.tStartC) < 1e-9);
  // Exactly the target hot pressure / predicted hot temp at the end of lap N.
  const atTarget = traj.points.find((pt) => Math.abs(pt.t - traj.targetTimeS) < 1e-9);
  assert.ok(atTarget, 'target lap boundary is sampled');
  assert.ok(Math.abs(atTarget.pressureBar - 1.8) < 1e-9);
  assert.ok(Math.abs(atTarget.tempC - p.predictedHotTempC) < 1e-9);
  // Every lap end is sampled; the points are time-ordered; warm-up is monotone.
  for (const tEnd of traj.lapEndsS) {
    assert.ok(traj.points.some((pt) => Math.abs(pt.t - tEnd) < 1e-9), `lap end ${tEnd} sampled`);
  }
  for (let i = 1; i < traj.points.length; i++) {
    assert.ok(traj.points[i].t > traj.points[i - 1].t);
    assert.ok(traj.points[i].pressureBar >= traj.points[i - 1].pressureBar - 1e-9);
  }
  const last = traj.points[traj.points.length - 1];
  assert.ok(last.pressureBar > 1.8, 'pressure keeps rising past the target lap');
  assert.ok(Math.abs(last.t - traj.totalS) < 1e-9);
  // A target lap time rescales the clock.
  const paced = predictCornerTrajectory(model, { ...inputs, targetLapTimeS: p.lapTimeTypS * 1.1 });
  assert.ok(Math.abs(paced.lapTimeS - p.lapTimeTypS * 1.1) < 1e-9);
  // An explicit horizon is honoured.
  assert.equal(predictCornerTrajectory(model, inputs, { horizonLaps: 7 }).lapEndsS.length, 8);
});
