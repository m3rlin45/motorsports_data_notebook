import test from 'node:test';
import assert from 'node:assert/strict';

import { restorePredictionSettings } from '../js/settings.js';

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
