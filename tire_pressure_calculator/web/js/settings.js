// Settings migration for the web app: kept apart from app.js (which owns
// the DOM and localStorage) so node --test can exercise it. Mirrors the
// .NET heads' AppSettings.Migrate (Core/Settings.cs).

import { isTrackCondition } from './model.js';

// Brings settings saved by an older build up to this one, in place. The
// track condition is dry or wet since 2026-12-12: a saved 'damp' (or
// anything else that is not a track state) loads as 'dry', and the targets
// remembered under such a condition ("car|compound|condition" keys) are
// dropped, since that configuration can never be opened again.
export function migrateSettings(settings) {
  const p = settings.Prediction;
  p.Condition = isTrackCondition(p.Condition) ? p.Condition.toLowerCase() : 'dry';
  if (!settings.TargetMemory || typeof settings.TargetMemory !== 'object') settings.TargetMemory = {};
  for (const key of Object.keys(settings.TargetMemory)) {
    if (!isTrackCondition(key.slice(key.lastIndexOf('|') + 1))) delete settings.TargetMemory[key];
  }
  return settings;
}
