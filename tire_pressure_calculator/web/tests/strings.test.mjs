import test from 'node:test';
import assert from 'node:assert/strict';

import { STRINGS, SUPPORTED_LANGUAGES, resolveLanguage } from '../js/strings.js';

const REQUIRED_KEYS = [
  'LanguageLabel', 'LanguageAuto', 'LanguageEnglish', 'LanguageJapanese',
  'ModeLabel', 'ModeManual', 'ModePrediction', 'ModelUnavailable',
  'CurrentTemp', 'TargetTempCorr', 'PredictedHotTemp', 'TargetBar', 'SetCold',
  'ResetButton', 'Track', 'Car', 'Condition', 'LapWithinStint', 'Ambient',
  'CloudCover', 'TargetLapTime', 'Compound', 'ConditionDry', 'ConditionWet',
  'ConditionHint', 'TempAdjustZero', 'TempAdjustFormat', 'PredictedHotPrefix',
  'LastUpdatedFormat', 'PreviewButton', 'SetupButton', 'ChartLapAxis', 'ChartOutLap',
  'GsiAttribution', 'PaceOutsideSupport', 'PaceNoSolution', 'PickRawCarHint',
];

test('each supported language has the same keys and all required messages', () => {
  assert.deepEqual(Object.keys(STRINGS).sort(), [...SUPPORTED_LANGUAGES].sort());
  const keys = Object.keys(STRINGS.en).sort();
  for (const lang of SUPPORTED_LANGUAGES) {
    assert.deepEqual(Object.keys(STRINGS[lang]).sort(), keys, lang);
    for (const key of keys) {
      assert.ok(STRINGS[lang][key]?.trim(), `${lang}: ${key}`);
    }
  }
  for (const key of REQUIRED_KEYS) assert.ok(Object.hasOwn(STRINGS.en, key), key);
});

test('Japanese translates the main controls and both languages keep format placeholders', () => {
  for (const key of ['ModeManual', 'ResetButton', 'Track']) {
    assert.notEqual(STRINGS.ja[key], STRINGS.en[key], key);
  }
  for (const lang of SUPPORTED_LANGUAGES) {
    assert.match(STRINGS[lang].TempAdjustFormat, /\{0\}/);
    assert.match(STRINGS[lang].LastUpdatedFormat, /\{0\}/);
  }
});

test('language preference resolution', () => {
  assert.equal(resolveLanguage('en', 'ja-JP'), 'en');
  assert.equal(resolveLanguage('ja', 'en-US'), 'ja');
  assert.equal(resolveLanguage('auto', 'ja-JP'), 'ja');
  assert.equal(resolveLanguage('auto', 'en-US'), 'en');
  assert.equal(resolveLanguage('auto', 'fr-FR'), 'en');
  assert.equal(resolveLanguage('', undefined), 'en');
  assert.equal(resolveLanguage('klingon', 'ja-JP'), 'en');
});
