// Pure model logic for the tire pressure calculator web app.
//
// JS port of the C# Core modeling layer, which is itself a port of the
// Python source of truth:
//   - EnergyBalance:    src/motorsports_data_notebook/tire_model/energy_balance.py
//   - TireModel/lookups + predictCorner: src/motorsports_data_notebook/tire_model/predict.py
//
// Any change here MUST be mirrored in the Python module and the C# Core
// (Core/Services/Modeling/*), and is pinned against the shared fixture at
// Tests/Fixtures/python_predictions.json by web/tests/model.test.mjs.

export const P_ATM_BAR = 1.0;
export const T_ZERO_C_TO_K = 273.15;

// v5 drops the per-track constant c_track (the circuit enters only through
// its per-corner heat input q_typ_by_corner / outlap_q_by_corner) and adds
// an informational `heat_input` block (ignored here). Older artifacts
// carried K values fitted against c_track and are no longer loadable.
// v6 (#547): the entry tables hold simulated rows only; a v5 artifact's
// logged rows are never read, so it loads too. Mirrors TireModel.cs.
export const SUPPORTED_SCHEMA_VERSION = 6;

// The entry tables per raw car beside the pooled ones (#383; additive in
// schema 5): a car `car_aliases` pools under another name has its entries
// in these, under its own name. Mirrors predict.py.
export const RAW_CAR_TABLES = {
  g2_typ_by_track_car_cond: 'g2_typ_by_track_raw_car_cond',
  lap_time_typ_by_track_car_cond: 'lap_time_typ_by_track_raw_car_cond',
  outlap_typ_by_track_car_cond: 'outlap_typ_by_track_raw_car_cond',
};
export const MIN_SUPPORTED_SCHEMA_VERSION = 5;

// Where an entry row's numbers come from (its `source`, absent meaning
// logged): 'sim' is a lap simulated on a committed track, whose road bank is
// processed from GSI's elevation tiles. A prediction reads simulated rows
// only (#547), so every prediction shows GSI's attribution. Mirrors
// predict.py.
export const SIM = 'sim';

// The entry tables a prediction reads: the heat (with its pace curve), the
// lap time and the out-lap. Mirrors predict.py's ENTRY_TABLES.
export const ENTRY_TABLES = [
  'g2_typ_by_track_car_cond', 'lap_time_typ_by_track_car_cond', 'outlap_typ_by_track_car_cond',
];

// No simulated entry answers the cell (track, car, condition): the
// calculators make no prediction there (#547), rather than answer it from
// logged laps. Mirrors predict.py's NoPrediction.
export class NoPredictionError extends Error {
  constructor(track, car, condition) {
    super(`no prediction for ${car} at ${track} (${condition}): the simulation has no entry for this cell`);
    this.name = 'NoPredictionError';
    this.track = track;
    this.car = car;
    this.condition = condition;
  }
}

// How a simulated pace curve answers the prediction's lap time (its
// `support`): answered either way, flagged unless 'ok'. Mirrors predict.py.
export const PACE_OK = 'ok';
export const PACE_OUTSIDE_SUPPORT = 'outside_support';
export const PACE_NO_SOLUTION = 'no_solution';

// The last element of a compound K's source where the K is the car's fitted
// K of the condition times the compound's multiplier (lookupCompoundK).
// Mirrors predict.py.
export const CAR_K_X_MULTIPLIER = 'car_k_x_multiplier';

const isSim = (r) => r.source === SIM;

// C# Math.Round uses banker's rounding (half to even); mirror it so the
// web app displays the exact same values as the desktop/Android heads.
export function roundTo(value, digits) {
  const factor = 10 ** digits;
  const x = value * factor;
  const floor = Math.floor(x);
  if (Math.abs(x - floor - 0.5) < Number.EPSILON) {
    return (floor % 2 === 0 ? floor : floor + 1) / factor;
  }
  return Math.round(x) / factor;
}

export function tEffectiveC(tAirC, tRoadC, wRoad) {
  if (wRoad < 0 || wRoad > 1) throw new RangeError(`w_road must be in [0, 1]; got ${wRoad}`);
  return (1 - wRoad) * tAirC + wRoad * tRoadC;
}

// Closed-form warmup from the tire's starting temperature tStartC (default:
// in equilibrium at tEffC). The start excess decays with the same tau:
//   T(t) = T_eff + K*q*(1 - e^{-t/tau}) + (T_start - T_eff)*e^{-t/tau}
// Schema v5 carries no per-track constant: the circuit enters only through
// its per-corner heat input q.
export function warmupCurveC(tSeconds, tEffC, kKelvinPerG2, g2Typ, tauSec, tStartC = null) {
  if (tauSec <= 0) throw new RangeError(`tau_sec must be > 0; got ${tauSec}`);
  if (tSeconds < 0) throw new RangeError(`t_seconds must be >= 0; got ${tSeconds}`);
  const decay = Math.exp(-tSeconds / tauSec);
  const warmupFrac = 1 - decay;
  const deltaTInf = kKelvinPerG2 * g2Typ;
  const start = tStartC ?? tEffC;
  return tEffC + deltaTInf * warmupFrac + (start - tEffC) * decay;
}

// Warm-up from pit exit: the out-lap (gentler, its own rolling time) from
// tStartC, then the flying laps from the temperature at the end of the
// out-lap. Exact for piecewise-constant g². Returns [tAfterOutlap, tHot].
export function warmupTwoStageC(
  tOutlapS, g2Outlap, tFlyingS, g2Flying, tEffC, kKelvinPerG2, tauSec, tStartC) {
  const tAfterOut = warmupCurveC(
    Math.max(0, tOutlapS), tEffC, kKelvinPerG2, g2Outlap, tauSec, tStartC);
  const tHot = warmupCurveC(
    Math.max(0, tFlyingS), tEffC, kKelvinPerG2, g2Flying, tauSec, tAfterOut);
  return [tAfterOut, tHot];
}

// Invert Gay-Lussac: cold gauge pressure from target hot gauge pressure +
// hot/cold temperatures (gauge <-> absolute via +pAtm).
export function gayLussacColdPressureBar(targetHotPressureBar, tHotC, tColdC, pAtmBar = P_ATM_BAR) {
  const tColdK = tColdC + T_ZERO_C_TO_K;
  const tHotK = tHotC + T_ZERO_C_TO_K;
  if (tHotK <= 0 || tColdK <= 0) {
    throw new RangeError(`Absolute temperatures must be positive (got T_hot_K=${tHotK}, T_cold_K=${tColdK})`);
  }
  const pHotAbs = targetHotPressureBar + pAtmBar;
  const pColdAbs = pHotAbs * (tColdK / tHotK);
  return pColdAbs - pAtmBar;
}

// Track-surface temperature proxy from air temp + cloud cover.
// 0 % cloud cover => T_air + deltaSunMaxC; 100 % => T_air.
export function tRoadProxyC(tAirC, cloudCoverPct, sunFactor = 1.0, deltaSunMaxC = 10.0) {
  if (cloudCoverPct === null || cloudCoverPct === undefined) return tAirC;
  const clamped = Math.max(0, Math.min(100, cloudCoverPct));
  return tAirC + deltaSunMaxC * (1 - clamped / 100) * sunFactor;
}

// ---- Manual-mode helpers (port of TireCornerViewModel math) ----

// Percent adjustment applied in Kelvin space, rounded to 0.1 degC.
export function adjustedHotTempC(targetHotTempC, adjustPercent) {
  const baseK = targetHotTempC + T_ZERO_C_TO_K;
  const adjustedK = baseK * (1 + adjustPercent / 100);
  return roundTo(adjustedK - T_ZERO_C_TO_K, 1);
}

// Displayed "Set Cold" value: Gay-Lussac inversion rounded to 3 decimals,
// with the same non-physical-temperature guard as the corner view model.
export function cornerColdPressureBar(targetHotPressureBar, effectiveHotTempC, currentTempC) {
  if (effectiveHotTempC + T_ZERO_C_TO_K <= 0) return 0;
  if (currentTempC + T_ZERO_C_TO_K <= 0) return 0;
  return roundTo(gayLussacColdPressureBar(targetHotPressureBar, effectiveHotTempC, currentTempC), 3);
}

// The track states a prediction is asked for (predict.py's
// TRACK_CONDITIONS): dry or wet. 'damp', the third state of models before
// 2026-12-12, is not one of them.
export const TRACK_CONDITIONS = Object.freeze(['dry', 'wet']);

// True for 'dry' or 'wet', in any case.
export function isTrackCondition(condition) {
  return typeof condition === 'string' && TRACK_CONDITIONS.includes(condition.toLowerCase());
}

// ---- Condition fallback chain (mirrors predict.py:_CONDITION_FALLBACK) ----

const CONDITION_CHAIN = {
  dry: ['dry'],
  wet: ['wet', 'dry'], // no wet data: the dry entry
};

export function conditionChain(condition) {
  return CONDITION_CHAIN[condition] ?? [condition, 'dry'];
}

const average = (rows, pick) => rows.reduce((s, r) => s + pick(r), 0) / rows.length;
const sum = (rows, pick) => rows.reduce((s, r) => s + pick(r), 0);

// Per-corner value from a v5 {fl, fr, rl, rr} map, else the entry's corner
// mean. A null corner (or a map without that corner) keeps the mean, so
// pre-v5 artifacts produce identical numbers.
const perCornerOr = (byCorner, corner, mean) => {
  if (corner === null || corner === undefined || !byCorner) return mean;
  const v = byCorner[corner];
  return typeof v === 'number' ? v : mean;
};

// Piecewise-linear interpolation clamped to the endpoints. Must stay in
// lockstep with the Python and C# implementations (pinned by the parity
// fixture).
export function interpClamped(x, xs, ys) {
  if (x <= xs[0]) return ys[0];
  if (x >= xs[xs.length - 1]) return ys[ys.length - 1];
  for (let i = 1; i < xs.length; i++) {
    if (x <= xs[i]) {
      const w = (x - xs[i - 1]) / (xs[i] - xs[i - 1]);
      return ys[i - 1] + w * (ys[i] - ys[i - 1]);
    }
  }
  return ys[ys.length - 1];
}

// In-memory wrapper around the parsed tire_model.json (schema v3; v2
// artifacts still load). Adds the lookup helpers + fallback chains that
// mirror the Python predictor.
export class TireModel {
  constructor(dto) {
    if (dto.schema_version < MIN_SUPPORTED_SCHEMA_VERSION
        || dto.schema_version > SUPPORTED_SCHEMA_VERSION) {
      throw new Error(
        `Unsupported tire_model.json schema_version ${dto.schema_version}; ` +
        `expected ${MIN_SUPPORTED_SCHEMA_VERSION}-${SUPPORTED_SCHEMA_VERSION}. ` +
        'Rebuild with `just tire-build-warmup-table`.');
    }
    this.dto = dto;
  }

  // The cars the model's constants were fitted as (FJ, Inferno 86).
  get fittedCars() {
    return [...new Set(this.dto.tau_sec_by_car_corner_cond.map((r) => r.car))].sort();
  }

  isFittedCar(car) { return this.fittedCars.includes(car); }

  // The simulated heat rows, of the pooled and the raw-car table: what
  // the pickers offer.
  get simulatedHeatRows() {
    return [
      ...this.dto.g2_typ_by_track_car_cond,
      ...(this.dto[RAW_CAR_TABLES.g2_typ_by_track_car_cond] ?? []),
    ].filter(isSim);
  }

  // The cars offered for selection: each car with a simulated entry (a raw
  // car pooled under another name by its own name, #383: KK-SII, KK-F,
  // KK-F-V2; the pooled FJ has none). Mirrors predict.py's offered.
  get availableCars() {
    return [...new Set(this.simulatedHeatRows.map((r) => r.car))].sort();
  }

  // The car to select for a saved one: kept where it is offered, else null
  // (the caller takes the first offered car). A saved pooled "FJ" from
  // before #383 is not offered: it has no simulated entry.
  selectableCar(saved) {
    return saved && this.availableCars.includes(saved) ? saved : null;
  }

  // Newest session that fed the fit, for the footer: the display-ready
  // track-local start time ("2026-10-02 14:23 JST") when the artifact has
  // it, else its date, else (older artifacts) the fit timestamp's date.
  get dataThrough() {
    const local = this.dto.data_through_local;
    if (typeof local === 'string' && local) return local;
    const d = this.dto.data_through_date;
    if (typeof d === 'string' && d) return d.slice(0, 10);
    const iso = this.dto.fit_at_utc;
    return typeof iso === 'string' && iso ? iso.slice(0, 10) : null;
  }

  // Resolve an alias-pooled car name (e.g. KK-F / KK-SII -> FJ) onto the
  // label the model was fitted with. Unknown cars pass through.
  resolveCar(car) {
    const aliases = this.dto.car_aliases;
    return (aliases && Object.prototype.hasOwnProperty.call(aliases, car)) ? aliases[car] : car;
  }

  // The table a car's entries are in: its own raw-car table for a car
  // car_aliases pools under another name, else `table`. Mirrors predict.py.
  entryTable(table, car) {
    return this.resolveCar(car) !== car ? RAW_CAR_TABLES[table] : table;
  }

  // The simulated row of an entry table at the exact cell (track, car,
  // condition), in the car's own table; null where the simulation wrote
  // none. The one lookup of every entry (#547): no condition fallback, no
  // average, no logged row. Mirrors predict.py's cell_row.
  cellRow(table, track, car, condition) {
    return (this.dto[this.entryTable(table, car)] ?? []).find(
      (r) => r.track_canonical === track && r.car === car && r.condition === condition && isSim(r))
      ?? null;
  }

  // Does the simulation answer the cell: a simulated heat, lap time and
  // out-lap row there? Mirrors predict.py's has_prediction.
  hasPrediction(track, car, condition) {
    return ENTRY_TABLES.every((t) => this.cellRow(t, track, car, condition) !== null);
  }

  // Every track with a simulated entry. Mirrors predict.py's offered.
  get availableTracks() {
    return [...new Set(this.simulatedHeatRows.map((r) => r.track_canonical))].sort();
  }

  // The artifact's conditions that are track states: an older artifact's
  // 'damp' is left out, no prediction is asked for it. Its default, or 'dry'
  // when that is not a track state.
  get availableConditions() { return this.dto.conditions.values.filter((c) => TRACK_CONDITIONS.includes(c)); }
  get defaultCondition() {
    const d = this.dto.conditions.default;
    return TRACK_CONDITIONS.includes(d) ? d : 'dry';
  }
  get wRoad() { return this.dto.energy_balance.w_road; }
  get sunFactorDefault() { return this.dto.energy_balance.t_road_proxy.sun_factor_default; }
  get deltaSunMaxC() { return this.dto.energy_balance.t_road_proxy.delta_sun_max_c; }
  get pAtmBar() { return this.dto.gay_lussac.p_atm_bar; }

  // The constants (tau, K, compound K, corner defaults, hot-pressure
  // targets) are the fitted car's: a raw name resolves through car_aliases.
  lookupTau(car, corner, condition) {
    car = this.resolveCar(car);
    const rows = this.dto.tau_sec_by_car_corner_cond;
    for (const cond of conditionChain(condition)) {
      const hit = rows.find((r) => r.car === car && r.corner === corner && r.condition === cond);
      if (hit) {
        return {
          valueSeconds: hit.value_seconds, stderrSeconds: hit.stderr_seconds,
          sourceBucket: `(${car}, ${corner}, ${cond})`, fromPrior: hit.from_prior,
        };
      }
    }
    const sameCC = rows.filter((r) => r.car === car && r.corner === corner);
    if (sameCC.length > 0) {
      return {
        valueSeconds: average(sameCC, (r) => r.value_seconds), stderrSeconds: 0,
        sourceBucket: `(${car}, ${corner})`, fromPrior: false,
      };
    }
    const sameCar = rows.filter((r) => r.car === car);
    if (sameCar.length > 0) {
      return {
        valueSeconds: average(sameCar, (r) => r.value_seconds), stderrSeconds: 0,
        sourceBucket: `(${car})`, fromPrior: false,
      };
    }
    return {
      valueSeconds: this.dto.priors_when_no_fit.tau_sec_seconds, stderrSeconds: 0,
      sourceBucket: '(prior)', fromPrior: true,
    };
  }

  lookupK(car, corner, condition) {
    car = this.resolveCar(car);
    const rows = this.dto.K_buckets;
    for (const cond of conditionChain(condition)) {
      const hit = rows.find(
        (r) => r.key.car === car && r.key.corner === corner && r.key.condition === cond);
      if (hit) {
        return {
          valueKelvinPerG2: hit.value_kelvin_per_g2, stderrKelvinPerG2: hit.stderr_kelvin_per_g2,
          nSamples: hit.n_samples,
          sourceBucket: `(${car}, ${corner}, ${cond})`, fromPrior: hit.from_prior,
        };
      }
    }
    const sameCC = rows.filter((r) => r.key.car === car && r.key.corner === corner);
    if (sameCC.length > 0) {
      return {
        valueKelvinPerG2: average(sameCC, (r) => r.value_kelvin_per_g2), stderrKelvinPerG2: 0,
        nSamples: sum(sameCC, (r) => r.n_samples),
        sourceBucket: `(${car}, ${corner})`, fromPrior: false,
      };
    }
    const sameCar = rows.filter((r) => r.key.car === car);
    if (sameCar.length > 0) {
      return {
        valueKelvinPerG2: average(sameCar, (r) => r.value_kelvin_per_g2), stderrKelvinPerG2: 0,
        nSamples: sum(sameCar, (r) => r.n_samples),
        sourceBucket: `(${car})`, fromPrior: false,
      };
    }
    return {
      valueKelvinPerG2: this.dto.priors_when_no_fit.K_kelvin_per_g2, stderrKelvinPerG2: 0,
      nSamples: 0, sourceBucket: '(prior)', fromPrior: true,
    };
  }

  // Typical flying-lap heat input of the cell's simulated row (the
  // per-corner q_typ when `corner` is given and the row carries
  // q_typ_by_corner, else g2_typ); null without a row.
  lookupG2(track, car, condition, corner = null) {
    const r = this.cellRow('g2_typ_by_track_car_cond', track, car, condition);
    return r ? { value: perCornerOr(r.q_typ_by_corner, corner, r.g2_typ) } : null;
  }

  // ---- Compound-aware K (base × compound multiplier) ----

  // Distinct compounds fitted for a car, for UI enumeration.
  availableCompounds(car) {
    car = this.resolveCar(car);
    const rows = this.dto.K_by_car_compound_corner_cond ?? [];
    return [...new Set(rows.filter((r) => r.car === car).map((r) => r.compound))].sort();
  }

  // A compound's fitted ratio to the car's base K (K_compound_multipliers);
  // 1 where the artifact has none.
  compoundMultiplier(car, compound) {
    car = this.resolveCar(car);
    const hit = (this.dto.K_compound_multipliers ?? []).find(
      (r) => r.car === car && r.compound === compound);
    return hit ? hit.multiplier : 1;
  }

  // Compound-specific K, or null when the artifact has none (caller keeps
  // the car's K). Order (predict.py:_lookup_compound_k): the compound's own
  // K of the condition; off the dry, the car's fitted K bucket of the
  // condition (not a prior) times the compound's multiplier, the decomposed
  // form K_base × m (source ends in CAR_K_X_MULTIPLIER); then the
  // compound's K down the rest of the condition chain (the dry).
  lookupCompoundK(car, compound, corner, condition) {
    car = this.resolveCar(car);
    const rows = this.dto.K_by_car_compound_corner_cond ?? [];
    const chain = conditionChain(condition);
    for (const cond of chain) {
      const hit = rows.find(
        (r) => r.car === car && r.compound === compound
          && r.corner === corner && r.condition === cond);
      if (hit) {
        return {
          valueKelvinPerG2: hit.value_kelvin_per_g2,
          stderrKelvinPerG2: hit.stderr_kelvin_per_g2 ?? 0,
          nSamples: hit.n_laps ?? 0,
          sourceBucket: `(${car}, ${compound}, ${corner}, ${cond})`,
          fromPrior: false,
        };
      }
      if (cond === chain[0] && cond !== 'dry') {
        const base = this.dto.K_buckets.find(
          (r) => r.key.car === car && r.key.corner === corner
            && r.key.condition === cond && !r.from_prior);
        if (base) {
          return {
            valueKelvinPerG2: base.value_kelvin_per_g2 * this.compoundMultiplier(car, compound),
            stderrKelvinPerG2: base.stderr_kelvin_per_g2,
            nSamples: base.n_samples,
            sourceBucket: `(${car}, ${compound}, ${corner}, ${cond}, ${CAR_K_X_MULTIPLIER})`,
            fromPrior: false,
          };
        }
      }
    }
    return null;
  }

  // Steady-state hot temp / hot pressure medians for UI prefills, via the
  // condition chain; null when the artifact has no entry (caller keeps its
  // static defaults).
  lookupCornerDefaults(car, corner, condition) {
    car = this.resolveCar(car);
    const rows = this.dto.corner_defaults_by_car_corner_cond ?? [];
    for (const cond of conditionChain(condition)) {
      const hit = rows.find(
        (r) => r.car === car && r.corner === corner && r.condition === cond);
      if (hit) {
        return {
          hotTempC: hit.hot_temp_c,
          hotPressureBar: hit.hot_pressure_bar,
          nLapsUsed: hit.n_laps_used ?? 0,
          source: cond === condition ? 'exact' : `fallback(${cond})`,
        };
      }
    }
    return null;
  }

  // Team hot-pressure target for (car, compound) from
  // hot_pressure_targets.yaml (bar gauge), or null when the artifact has
  // none for that pair (caller falls back to the measured median).
  lookupTargetHotPressure(car, compound) {
    if (!compound) return null;
    car = this.resolveCar(car);
    const rows = this.dto.target_hot_pressure_by_car_compound ?? [];
    const hit = rows.find((r) => r.car === car && r.compound === compound);
    return hit ? { targetHotPressureBar: hit.target_hot_pressure_bar } : null;
  }

  // ---- Target-lap-time pace scaling (schema v3) ----

  // The pace curve of the cell's simulated heat row; null without one.
  lookupG2PaceCurve(track, car, condition) {
    return this.cellRow('g2_typ_by_track_car_cond', track, car, condition)?.g2_vs_lap_time ?? null;
  }

  // Multiplier on the typical heat input for a target lap time; mirrors
  // the Python predictor's _g2_pace_scale. Preferred: ratio along the
  // bucket's simulated-lap curve — the corner's own series when `corner`
  // is given and the curve carries g2_by_corner, else the corner mean
  // (anchored at lap_time_typ so target === typical scales by exactly 1).
  // Fallback: the physics exponent. Clamped either way.
  g2PaceScale(track, car, condition, lapTimeTypS, targetLapTimeS, corner = null) {
    const paceCfg = this.dto.g2_lap_time_model ?? {};
    const lo = paceCfg.multiplier_clamp?.min ?? 0.4;
    const hi = paceCfg.multiplier_clamp?.max ?? 2.5;

    const curve = this.lookupG2PaceCurve(track, car, condition);
    if (curve) {
      const byCorner = curve.g2_by_corner;
      const series = (corner && byCorner && Array.isArray(byCorner[corner]))
        ? byCorner[corner] : curve.g2;
      const ref = interpClamped(lapTimeTypS, curve.lap_time_s, series);
      if (ref > 0) {
        const scale = interpClamped(targetLapTimeS, curve.lap_time_s, series) / ref;
        return { scale: Math.min(hi, Math.max(lo, scale)), source: 'curve' };
      }
    }
    const exponent = paceCfg.default_exponent ?? 3.0;
    const scale = (lapTimeTypS / targetLapTimeS) ** exponent;
    return { scale: Math.min(hi, Math.max(lo, scale)), source: 'exponent' };
  }

  // The cell's simulated out-lap (pit exit to the first start/finish
  // crossing): rolling seconds and heat, integrated first from the typed
  // pit-exit temperature; with a `corner`, an outlap_q_by_corner entry
  // supplies that corner's heat instead of outlap_g2. null without a row.
  lookupOutlap(track, car, condition, corner = null) {
    const r = this.cellRow('outlap_typ_by_track_car_cond', track, car, condition);
    return r ? { movingS: r.outlap_moving_s, g2: perCornerOr(r.outlap_q_by_corner, corner, r.outlap_g2) } : null;
  }

  // The cell's simulated typical lap time (the prefill); null without a row.
  lookupLapTime(track, car, condition) {
    const r = this.cellRow('lap_time_typ_by_track_car_cond', track, car, condition);
    return r ? { valueSeconds: r.lap_time_typ_s } : null;
  }

  // How the cell's simulated pace curve answers lapTimeS (the target, else
  // the typical lap time): 'no_solution' under its fastest knot (answered
  // there, the clamp), 'outside_support' outside its `support` (the lap
  // times of the car's logged range of use at the layout) or past its
  // slowest knot, else 'ok'; null for a row without a curve, or no row.
  // Display only. Mirrors predict.py's pace_status.
  paceStatus(track, car, condition, lapTimeS) {
    const curve = this.lookupG2PaceCurve(track, car, condition);
    if (!curve) return null;
    const xs = curve.lap_time_s;
    if (!(lapTimeS >= xs[0])) return PACE_NO_SOLUTION;
    const lo = curve.support?.lap_time_min_s;
    const hi = curve.support?.lap_time_max_s;
    if (lo === undefined || lo === null || hi === undefined || hi === null
        || lapTimeS > xs[xs.length - 1] || !(lo <= lapTimeS && lapTimeS <= hi)) {
      return PACE_OUTSIDE_SUPPORT;
    }
    return PACE_OK;
  }

}

// Per-corner cold-pressure prediction (port of CircuitPredictor.Predict /
// predict.py:predict_cold_pressure). Returns the recommended cold pressure
// plus the intermediate quantities.
export function predictCorner(model, {
  track, car, condition, lapWithinStint, ambientTempC,
  trackTempC = null, cloudCoverPct = null, corner,
  targetHotPressureBar, coldTireTempC = null, targetLapTimeS = null,
  compound = null, includeOutlap = true, outlapTimeS = null,
}) {
  const cond = condition.toLowerCase();
  if (!isTrackCondition(cond)) {
    throw new RangeError(`track_condition must be dry or wet; got '${condition}'`);
  }

  // The constants are the car the model was fitted as; the entries (heat,
  // pace curve, lap time, out-lap) are the simulated rows of the car asked
  // for, at the exact cell, and nothing else (#547).
  const entryCar = car;
  car = model.resolveCar(car);
  if (!model.hasPrediction(track, entryCar, cond)) throw new NoPredictionError(track, entryCar, cond);

  // One tire on all four corners — the compound applies to every corner.
  let k = model.lookupK(car, corner, cond);
  if (compound) {
    const hit = model.lookupCompoundK(car, compound, corner, cond);
    if (hit) k = hit;
  }
  const tau = model.lookupTau(car, corner, cond);
  // The circuit enters only through its per-corner heat input (v5 has no
  // track constant); entries without the map fall back to the mean.
  const g2 = model.lookupG2(track, entryCar, cond, corner);
  const lap = model.lookupLapTime(track, entryCar, cond);

  // T_road: user-supplied -> sun-cover proxy -> fall back to T_air.
  const tRoadC = trackTempC ?? tRoadProxyC(
    ambientTempC, cloudCoverPct, model.sunFactorDefault, model.deltaSunMaxC);
  const tEffC = tEffectiveC(ambientTempC, tRoadC, model.wRoad);

  // "What's the tire at right now?" -- Gay-Lussac cold side AND the warmup
  // curve's initial condition (a rested tire sits at T_air, not T_eff).
  const tColdC = coldTireTempC ?? ambientTempC;
  const tStartC = tColdC;

  // Target-lap-time feature: pace sets both time-on-track and tire energy
  // (the heat multiplier is per corner: the simulated lap loads them differently).
  let g2Scale = 1.0;
  let g2PaceSource = null;
  let lapTimeForClockS = lap.valueSeconds;
  let g2Value = g2.value;
  if (targetLapTimeS !== null && targetLapTimeS !== undefined) {
    if (!(targetLapTimeS > 0)) {
      throw new RangeError(`target lap time must be > 0; got ${targetLapTimeS}`);
    }
    const pace = model.g2PaceScale(track, entryCar, cond, lap.valueSeconds, targetLapTimeS, corner);
    g2Scale = pace.scale;
    g2PaceSource = pace.source;
    g2Value *= g2Scale;
    lapTimeForClockS = targetLapTimeS;
  }

  // Time at the end of flying lap N; the out-lap is a separate segment.
  const tAtLapNs = lapWithinStint * lapTimeForClockS;
  let outlapS = 0.0;
  let outlapG2 = 0.0;
  let outlapSource = null;
  if (includeOutlap) {
    const o = model.lookupOutlap(track, entryCar, cond, corner);
    outlapS = o.movingS; outlapG2 = o.g2; outlapSource = SIM;
    if (outlapTimeS !== null && outlapTimeS !== undefined) {
      if (!(outlapTimeS >= 0)) throw new RangeError(`outlap time must be >= 0; got ${outlapTimeS}`);
      outlapS = outlapTimeS;
      outlapSource = `${SIM}+override`;
    }
  }
  const paceStatus = model.paceStatus(track, entryCar, cond, lapTimeForClockS);

  const warmupFrac = tau.valueSeconds > 0 ? 1 - Math.exp(-tAtLapNs / tau.valueSeconds) : 0;
  const deltaTInf = k.valueKelvinPerG2 * g2Value;
  const [tAfterOutlapC, tHotC] = warmupTwoStageC(
    outlapS, outlapG2, tAtLapNs, g2Value, tEffC, k.valueKelvinPerG2,
    tau.valueSeconds, tStartC);

  const coldPressureBar = gayLussacColdPressureBar(
    targetHotPressureBar, tHotC, tColdC, model.pAtmBar);

  return {
    corner,
    coldPressureBar,
    predictedHotTempC: tHotC,
    targetHotPressureBar,
    kKelvinPerG2: k.valueKelvinPerG2,
    tauSec: tau.valueSeconds,
    g2Typ: g2Value,
    lapTimeTypS: lap.valueSeconds,
    tAtLapNs,
    warmupFrac,
    deltaTInfKelvin: deltaTInf,
    tEffC,
    tAirC: ambientTempC,
    tRoadC,
    tColdC,
    tStartC,
    kSourceBucket: k.sourceBucket,
    kFromPrior: k.fromPrior,
    kNSamples: k.nSamples,
    targetLapTimeS,
    g2Scale,
    g2PaceSource,
    outlapTimeS: outlapS,
    outlapG2,
    outlapSource,
    tAfterOutlapC,
    paceStatus,
  };
}

// ---- Stint trajectory (Preview) ----

// Temperature and gauge pressure of one corner over a stint, from pit
// exit at the recommended cold pressure: what the gauge would read as
// the car runs. The temperature follows the same two-stage warm-up as
// predictCorner (out-lap, then flying laps at the target pace); the
// pressure follows it by Gay-Lussac from the cold set point, so it
// reaches the target hot pressure exactly at the end of the target lap
// and keeps rising past it as the tire keeps warming.
//
// `horizonLaps` flying laps are covered (default: five times the target
// lap, at least ten laps); `samplesPerLap` points per lap plus every lap
// boundary. Returns the underlying prediction, the clock lap time, the
// time at the end of each lap (index 0 = end of the out-lap), the target
// lap's time, and the sampled points.
export function predictCornerTrajectory(model, inputs, { horizonLaps = null, samplesPerLap = 20 } = {}) {
  const p = predictCorner(model, inputs);
  const lapS = p.targetLapTimeS ?? p.lapTimeTypS;
  const laps = horizonLaps ?? Math.max(10, inputs.lapWithinStint * 5);
  const totalS = p.outlapTimeS + laps * lapS;
  const pColdAbs = p.coldPressureBar + model.pAtmBar;
  const tColdK = p.tColdC + T_ZERO_C_TO_K;

  const tempAt = (t) => (t <= p.outlapTimeS
    ? warmupCurveC(t, p.tEffC, p.kKelvinPerG2, p.outlapG2, p.tauSec, p.tStartC)
    : warmupCurveC(t - p.outlapTimeS, p.tEffC, p.kKelvinPerG2, p.g2Typ, p.tauSec, p.tAfterOutlapC));
  const pressureAt = (tempC) => pColdAbs * (tempC + T_ZERO_C_TO_K) / tColdK - model.pAtmBar;

  const lapEndsS = [];
  for (let k = 0; k <= laps; k++) lapEndsS.push(p.outlapTimeS + k * lapS);

  const times = new Set([0, p.outlapTimeS, ...lapEndsS]);
  const step = lapS / samplesPerLap;
  for (let t = 0; t < totalS; t += step) times.add(t);
  const points = [...times].filter((t) => t <= totalS).sort((a, b) => a - b).map((t) => {
    const tempC = tempAt(t);
    return { t, tempC, pressureBar: pressureAt(tempC) };
  });

  return {
    prediction: p,
    lapTimeS: lapS,
    outlapS: p.outlapTimeS,
    lapEndsS,
    targetTimeS: p.outlapTimeS + inputs.lapWithinStint * lapS,
    totalS,
    points,
  };
}
