// Pure model logic for the tire pressure calculator web app.
//
// JavaScript port of the Python reference model:
//   - EnergyBalance:    src/motorsports_data_notebook/tire_model/energy_balance.py
//   - TireModel/lookups + predictCorner: src/motorsports_data_notebook/tire_model/predict.py
//
// web/tests/model.test.mjs checks parity against the Python-generated fixture
// in web/tests/fixtures/python_predictions.json.

export const P_ATM_BAR = 1.0;
export const T_ZERO_C_TO_K = 273.15;

export const SUPPORTED_SCHEMA_VERSION = 5;

export const RAW_CAR_TABLES = {
  g2_typ_by_track_car_cond: 'g2_typ_by_track_raw_car_cond',
  lap_time_typ_by_track_car_cond: 'lap_time_typ_by_track_raw_car_cond',
  outlap_typ_by_track_car_cond: 'outlap_typ_by_track_raw_car_cond',
};

export const SIM = 'sim';
export const LOGGED = 'logged';

export const PACE_OK = 'ok';
export const PACE_OUTSIDE_SUPPORT = 'outside_support';
export const PACE_NO_SOLUTION = 'no_solution';

export const CAR_K_X_MULTIPLIER = 'car_k_x_multiplier';

const AVERAGED_STEPS = ['track_car_pooled', 'track_pooled', 'global'];

const isSim = (r) => (r.source ?? LOGGED) === SIM;

const logged = (rows) => rows.filter((r) => !isSim(r));

export function rowProvenance(rows) {
  return rows.some(isSim) ? SIM : LOGGED;
}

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

export function warmupCurveC(tSeconds, tEffC, kKelvinPerG2, g2Typ, tauSec, tStartC = null) {
  if (tauSec <= 0) throw new RangeError(`tau_sec must be > 0; got ${tauSec}`);
  if (tSeconds < 0) throw new RangeError(`t_seconds must be >= 0; got ${tSeconds}`);
  const decay = Math.exp(-tSeconds / tauSec);
  const warmupFrac = 1 - decay;
  const deltaTInf = kKelvinPerG2 * g2Typ;
  const start = tStartC ?? tEffC;
  return tEffC + deltaTInf * warmupFrac + (start - tEffC) * decay;
}

export function warmupTwoStageC(
  tOutlapS, g2Outlap, tFlyingS, g2Flying, tEffC, kKelvinPerG2, tauSec, tStartC) {
  const tAfterOut = warmupCurveC(
    Math.max(0, tOutlapS), tEffC, kKelvinPerG2, g2Outlap, tauSec, tStartC);
  const tHot = warmupCurveC(
    Math.max(0, tFlyingS), tEffC, kKelvinPerG2, g2Flying, tauSec, tAfterOut);
  return [tAfterOut, tHot];
}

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

export function tRoadProxyC(tAirC, cloudCoverPct, sunFactor = 1.0, deltaSunMaxC = 10.0) {
  if (cloudCoverPct === null || cloudCoverPct === undefined) return tAirC;
  const clamped = Math.max(0, Math.min(100, cloudCoverPct));
  return tAirC + deltaSunMaxC * (1 - clamped / 100) * sunFactor;
}


export function adjustedHotTempC(targetHotTempC, adjustPercent) {
  const baseK = targetHotTempC + T_ZERO_C_TO_K;
  const adjustedK = baseK * (1 + adjustPercent / 100);
  return roundTo(adjustedK - T_ZERO_C_TO_K, 1);
}

export function cornerColdPressureBar(targetHotPressureBar, effectiveHotTempC, currentTempC) {
  if (effectiveHotTempC + T_ZERO_C_TO_K <= 0) return 0;
  if (currentTempC + T_ZERO_C_TO_K <= 0) return 0;
  return roundTo(gayLussacColdPressureBar(targetHotPressureBar, effectiveHotTempC, currentTempC), 3);
}

export const TRACK_CONDITIONS = Object.freeze(['dry', 'wet']);

export function isTrackCondition(condition) {
  return typeof condition === 'string' && TRACK_CONDITIONS.includes(condition.toLowerCase());
}


const CONDITION_CHAIN = {
  dry: ['dry'],
  wet: ['wet', 'dry'], // no wet data: the dry entry
};

export function conditionChain(condition) {
  return CONDITION_CHAIN[condition] ?? [condition, 'dry'];
}

const average = (rows, pick) => rows.reduce((s, r) => s + pick(r), 0) / rows.length;
const sum = (rows, pick) => rows.reduce((s, r) => s + pick(r), 0);

const perCornerOr = (byCorner, corner, mean) => {
  if (corner === null || corner === undefined || !byCorner) return mean;
  const v = byCorner[corner];
  return typeof v === 'number' ? v : mean;
};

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

export class TireModel {
  constructor(dto) {
    const version = dto?.schema_version;
    if (version !== SUPPORTED_SCHEMA_VERSION) {
      throw new Error(
        `Unsupported tire_model.json schema_version ${JSON.stringify(version) ?? 'missing'}; ` +
        `expected ${SUPPORTED_SCHEMA_VERSION}. ` +
        'Rebuild with `just tire-build-warmup-table`.');
    }
    this.dto = dto;
  }

  get fittedCars() {
    return [...new Set(this.dto.tau_sec_by_car_corner_cond.map((r) => r.car))].sort();
  }

  isFittedCar(car) { return this.fittedCars.includes(car); }

  get availableCars() {
    const fitted = this.fittedCars;
    const aliases = this.dto.car_aliases ?? {};
    const split = new Set((this.dto[RAW_CAR_TABLES.g2_typ_by_track_car_cond] ?? [])
      .map((r) => r.car)
      .filter((raw) => this.resolveCar(raw) !== raw && fitted.includes(this.resolveCar(raw)))
      .map((raw) => this.resolveCar(raw)));
    const raws = Object.keys(aliases).filter((raw) => aliases[raw] !== raw && split.has(aliases[raw]));
    return [...fitted.filter((c) => !split.has(c)), ...raws].sort();
  }

  selectableCar(saved) {
    if (!saved) return null;
    const offered = this.availableCars;
    if (offered.includes(saved) || this.isFittedCar(saved)) return saved;
    const pooled = this.resolveCar(saved);
    return offered.includes(pooled) || this.isFittedCar(pooled) ? pooled : null;
  }

  get dataThrough() {
    const local = this.dto.data_through_local;
    if (typeof local === 'string' && local) return local;
    const d = this.dto.data_through_date;
    return typeof d === 'string' && d ? d.slice(0, 10) : null;
  }

  resolveCar(car) {
    const aliases = this.dto.car_aliases;
    return (aliases && Object.prototype.hasOwnProperty.call(aliases, car)) ? aliases[car] : car;
  }

  // The row of an entry table (g2 / lap time / out-lap) that answers
  // (track, car, condition) at one step of the condition chain: a raw car's
  // own row in the table's raw-car sibling (`*_by_track_raw_car_cond`, #383)
  // where it has one, else the fitted car's. A simulated row sits beside the
  // logged one and answers only its own exact condition (schema §9), chosen
  // by its `source` (absent: logged), never by its place in the table: at
  // the `exact` step the order is raw sim, raw logged, pooled sim, pooled
  // logged; at any other step (a condition fallback) only logged rows count,
  // the raw car's before the pooled car's. Mirrors predict.py's _entry_row.
  entryRow(table, track, car, condition, { exact = true } = {}) {
    const fit = this.resolveCar(car);
    const tables = [...(fit !== car ? [[RAW_CAR_TABLES[table], car]] : []), [table, fit]];
    const kinds = exact ? [SIM, LOGGED] : [LOGGED];
    for (const [name, who] of tables) {
      const rows = (this.dto[name] ?? []).filter(
        (r) => r.track_canonical === track && r.car === who && r.condition === condition);
      for (const kind of kinds) {
        const hit = rows.find((r) => (isSim(r) ? SIM : LOGGED) === kind);
        if (hit) return hit;
      }
    }
    return null;
  }

  entryRowsAtTrack(table, track, car) {
    const fit = this.resolveCar(car);
    if (fit !== car) {
      const own = logged((this.dto[RAW_CAR_TABLES[table]] ?? []).filter(
        (r) => r.track_canonical === track && r.car === car));
      if (own.length > 0) return own;
    }
    return logged((this.dto[table] ?? []).filter((r) => r.track_canonical === track && r.car === fit));
  }

  answeringRows(table, track, car, condition, { globalStep }) {
    for (const cond of conditionChain(condition)) {
      const exact = cond === condition;
      const hit = this.entryRow(table, track, car, cond, { exact });
      if (hit) return { rows: [hit], source: exact ? 'exact' : `fallback(${cond})` };
    }
    const sameTC = this.entryRowsAtTrack(table, track, car);
    if (sameTC.length > 0) return { rows: sameTC, source: 'track_car_pooled' };
    const rows = logged(this.dto[table] ?? []);
    const sameT = rows.filter((r) => r.track_canonical === track);
    if (sameT.length > 0) return { rows: sameT, source: 'track_pooled' };
    return { rows: globalStep ? rows : [], source: 'global' };
  }

  get availableTracks() {
    const observed = [
      ...this.dto.g2_typ_by_track_car_cond,
      ...(this.dto[RAW_CAR_TABLES.g2_typ_by_track_car_cond] ?? []),
    ].map((r) => r.track_canonical);
    return [...new Set(observed)].sort();
  }

  get availableConditions() { return this.dto.conditions.values.filter((c) => TRACK_CONDITIONS.includes(c)); }
  get defaultCondition() {
    const d = this.dto.conditions.default;
    return TRACK_CONDITIONS.includes(d) ? d : 'dry';
  }
  get wRoad() { return this.dto.energy_balance.w_road; }
  get sunFactorDefault() { return this.dto.energy_balance.t_road_proxy.sun_factor_default; }
  get deltaSunMaxC() { return this.dto.energy_balance.t_road_proxy.delta_sun_max_c; }
  get pAtmBar() { return this.dto.gay_lussac.p_atm_bar; }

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

  lookupG2(track, car, condition, corner = null) {
    const value = (r) => perCornerOr(r.q_typ_by_corner, corner, r.g2_typ);
    const { rows, source } = this.answeringRows(
      'g2_typ_by_track_car_cond', track, car, condition, { globalStep: true });
    if (rows.length === 0) return { value: 0.7, nLapsUsed: 0, source: 'global' };
    if (!AVERAGED_STEPS.includes(source)) {
      return { value: value(rows[0]), nLapsUsed: rows[0].n_laps_used, source };
    }
    return {
      value: average(rows, value),
      nLapsUsed: source === 'global' ? 0 : sum(rows, (r) => r.n_laps_used), source,
    };
  }


  availableCompounds(car) {
    car = this.resolveCar(car);
    const rows = this.dto.K_by_car_compound_corner_cond ?? [];
    return [...new Set(rows.filter((r) => r.car === car).map((r) => r.compound))].sort();
  }

  compoundMultiplier(car, compound) {
    car = this.resolveCar(car);
    const hit = (this.dto.K_compound_multipliers ?? []).find(
      (r) => r.car === car && r.compound === compound);
    return hit ? hit.multiplier : 1;
  }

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

  lookupTargetHotPressure(car, compound) {
    if (!compound) return null;
    car = this.resolveCar(car);
    const rows = this.dto.target_hot_pressure_by_car_compound ?? [];
    const hit = rows.find((r) => r.car === car && r.compound === compound);
    return hit ? { targetHotPressureBar: hit.target_hot_pressure_bar } : null;
  }


  lookupG2PaceCurve(track, car, condition) {
    const { rows, source } = this.answeringRows(
      'g2_typ_by_track_car_cond', track, car, condition, { globalStep: true });
    if (AVERAGED_STEPS.includes(source) || rows.length === 0) return null;
    return rows[0].g2_vs_lap_time ?? null;
  }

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

  lookupOutlap(track, car, condition, corner = null) {
    const g2 = (r) => perCornerOr(r.outlap_q_by_corner, corner, r.outlap_g2);
    const { rows, source } = this.answeringRows(
      'outlap_typ_by_track_car_cond', track, car, condition, { globalStep: false });
    if (rows.length === 0) return null;
    if (!AVERAGED_STEPS.includes(source)) {
      const hit = rows[0];
      return { movingS: hit.outlap_moving_s, g2: g2(hit), nLapsUsed: hit.n_laps_used, source };
    }
    return {
      movingS: average(rows, (r) => r.outlap_moving_s), g2: average(rows, g2),
      nLapsUsed: sum(rows, (r) => r.n_laps_used), source,
    };
  }

  lookupLapTime(track, car, condition) {
    const { rows, source } = this.answeringRows(
      'lap_time_typ_by_track_car_cond', track, car, condition, { globalStep: false });
    if (rows.length === 0) return { valueSeconds: 90.0, nLapsUsed: 0, source: 'global' };
    if (!AVERAGED_STEPS.includes(source)) {
      return { valueSeconds: rows[0].lap_time_typ_s, nLapsUsed: rows[0].n_laps_used, source };
    }
    return {
      valueSeconds: average(rows, (r) => r.lap_time_typ_s),
      nLapsUsed: sum(rows, (r) => r.n_laps_used), source,
    };
  }

  paceStatus(track, car, condition, lapTimeS) {
    const { rows, source } = this.answeringRows(
      'g2_typ_by_track_car_cond', track, car, condition, { globalStep: true });
    if (AVERAGED_STEPS.includes(source) || rowProvenance(rows) !== SIM) return null;
    const curve = rows[0].g2_vs_lap_time;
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

  isPooledSelection(car) {
    return !!car && this.isFittedCar(car) && !this.availableCars.includes(car);
  }

}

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

  const entryCar = car;
  car = model.resolveCar(car);

  let k = model.lookupK(car, corner, cond);
  if (compound) {
    const hit = model.lookupCompoundK(car, compound, corner, cond);
    if (hit) k = hit;
  }
  const tau = model.lookupTau(car, corner, cond);
  const g2 = model.lookupG2(track, entryCar, cond, corner);
  const lap = model.lookupLapTime(track, entryCar, cond);

  const tRoadC = trackTempC ?? tRoadProxyC(
    ambientTempC, cloudCoverPct, model.sunFactorDefault, model.deltaSunMaxC);
  const tEffC = tEffectiveC(ambientTempC, tRoadC, model.wRoad);

  const tColdC = coldTireTempC ?? ambientTempC;
  const tStartC = tColdC;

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

  const tAtLapNs = lapWithinStint * lapTimeForClockS;
  let outlapS = 0.0;
  let outlapG2 = 0.0;
  let outlapSource = null;
  if (includeOutlap) {
    const o = model.lookupOutlap(track, entryCar, cond, corner);
    if (o) { outlapS = o.movingS; outlapG2 = o.g2; outlapSource = o.source; }
    if (outlapTimeS !== null && outlapTimeS !== undefined) {
      if (!(outlapTimeS >= 0)) throw new RangeError(`outlap time must be >= 0; got ${outlapTimeS}`);
      outlapS = outlapTimeS;
      outlapSource = `${outlapSource ?? 'none'}+override`;
    }
  }
  const heatProvenance = rowProvenance(model.answeringRows(
    'g2_typ_by_track_car_cond', track, entryCar, cond, { globalStep: true }).rows);
  const lapTimeProvenance = rowProvenance(model.answeringRows(
    'lap_time_typ_by_track_car_cond', track, entryCar, cond, { globalStep: false }).rows);
  const outRows = includeOutlap ? model.answeringRows(
    'outlap_typ_by_track_car_cond', track, entryCar, cond, { globalStep: false }).rows : [];
  const outlapProvenance = outRows.length > 0 ? rowProvenance(outRows) : null;
  const usesSimulation = [heatProvenance, lapTimeProvenance, outlapProvenance].includes(SIM);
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
    heatProvenance,
    lapTimeProvenance,
    outlapProvenance,
    usesSimulation,
    paceStatus,
  };
}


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
