import test from 'node:test';
import assert from 'node:assert/strict';

import { restorePredictionSettings, modelSelection, cornerPressureForMode } from '../js/settings.js';

const restore = (saved) => restorePredictionSettings({
  Prediction: { Condition: 'dry', Car: null, LapWithinStint: 5 },
  TargetMemory: {},
}, saved);

test('a saved condition other than dry or wet loads as dry', () => {
  for (const [condition, loaded] of [
    ['damp', 'dry'], ['Damp', 'dry'], ['monsoon', 'dry'], [null, 'dry'], [undefined, 'dry'], [3, 'dry'],
    ['wet', 'wet'], ['WET', 'wet'], ['dry', 'dry'],
  ]) {
    const s = restore({ Prediction: { Car: 'FJ', Condition: condition, LapWithinStint: 7 } });
    assert.equal(s.Prediction.Condition, loaded, String(condition));
    assert.equal(s.Prediction.Car, 'FJ');
    assert.equal(s.Prediction.LapWithinStint, 7);
  }
});

test('restoring settings preserves saved targets', () => {
  const memory = {
    'FJ|DRY|damp': { fl: { TargetHotTemp: 70, TargetHotPressure: 1.6 } },
    'FJ|DRY|dry': { fl: { TargetHotTemp: 75, TargetHotPressure: 1.7 } },
    'FJ|DRY|wet': { fl: { TargetHotTemp: 60, TargetHotPressure: 1.5 } },
  };
  const s = restore({ Prediction: { Condition: 'damp' }, TargetMemory: memory });
  assert.equal(s.Prediction.Condition, 'dry');
  assert.deepEqual(s.TargetMemory, {
    'FJ|DRY|damp': { fl: { TargetHotTemp: 70, TargetHotPressure: 1.6 } },
    'FJ|DRY|dry': { fl: { TargetHotTemp: 75, TargetHotPressure: 1.7 } },
    'FJ|DRY|wet': { fl: { TargetHotTemp: 60, TargetHotPressure: 1.5 } },
  });
});

test('missing or invalid memory leaves the default intact', () => {
  for (const TargetMemory of [undefined, null, 'invalid', []]) {
    const s = restore({ TargetMemory });
    assert.equal(s.Prediction.Condition, 'dry');
    assert.deepEqual(s.TargetMemory, {});
  }
});


test('a saved unsupported track or car stays selected and is disabled instead of replaced', () => {
  for (const [available, saved] of [
    [['KK-F', 'KK-SII'], 'FJ'], [['fuji', 'motegi'], 'motegi_east'],
  ]) {
    const restored = modelSelection(available, saved);
    assert.equal(restored.value, saved);
    assert.deepEqual(restored.options.at(-1), { value: saved, label: saved, disabled: true });
    assert.equal(modelSelection(available, null).value, available[0]);
    assert.equal(modelSelection(available, available[1]).value, available[1]);
  }
});

test('an unanswered prediction displays no set-cold pressure, even with saved manual targets', () => {
  const corner = { TargetHotPressure: 1.8, TargetHotTemp: 80, CurrentTemp: 20 };
  assert.equal(cornerPressureForMode(true, null, corner, 0), null);
  assert.equal(cornerPressureForMode(false, null, corner, 0), 1.324);
  assert.equal(cornerPressureForMode(true, { coldPressureBar: 1.23456 }, corner, 0), 1.235);
});
