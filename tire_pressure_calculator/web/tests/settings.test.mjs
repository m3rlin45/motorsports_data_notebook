// Settings migration (js/settings.js), applied by app.js to what it loads
// from localStorage. Mirrors the C# AppSettingsTests.

import test from 'node:test';
import assert from 'node:assert/strict';

import { migrateSettings } from '../js/settings.js';

const saved = (condition, TargetMemory = {}) => ({
  Prediction: { Car: 'FJ', Condition: condition, LapWithinStint: 7 },
  TargetMemory,
});

test('a saved condition other than dry or wet loads as dry', () => {
  // the track condition is dry or wet since 2026-12-12
  for (const [condition, loaded] of [
    ['damp', 'dry'], ['Damp', 'dry'], ['monsoon', 'dry'], [null, 'dry'], [undefined, 'dry'], [3, 'dry'],
    ['wet', 'wet'], ['WET', 'wet'], ['dry', 'dry'],
  ]) {
    const s = migrateSettings(saved(condition));
    assert.equal(s.Prediction.Condition, loaded, String(condition));
    assert.equal(s.Prediction.Car, 'FJ');
    assert.equal(s.Prediction.LapWithinStint, 7);
  }
});

test('targets remembered under damp are dropped, the others kept', () => {
  const s = migrateSettings(saved('damp', {
    'FJ|DRY|damp': { fl: { TargetHotTemp: 70, TargetHotPressure: 1.6 } },
    'FJ|DRY|dry': { fl: { TargetHotTemp: 75, TargetHotPressure: 1.7 } },
    'FJ|DRY|wet': { fl: { TargetHotTemp: 60, TargetHotPressure: 1.5 } },
    'Inferno 86||damp': { rr: { TargetHotTemp: 90, TargetHotPressure: 2.0 } },
  }));
  assert.deepEqual(Object.keys(s.TargetMemory).sort(), ['FJ|DRY|dry', 'FJ|DRY|wet']);
  assert.equal(s.TargetMemory['FJ|DRY|dry'].fl.TargetHotPressure, 1.7);
});

test('a missing memory is an empty one', () => {
  assert.deepEqual(migrateSettings(saved('dry', null)).TargetMemory, {});
});
