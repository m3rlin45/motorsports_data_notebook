import { isTrackCondition } from './model.js';

export function restorePredictionSettings(settings, saved) {
  const prediction = Object.assign(settings.Prediction, saved.Prediction ?? {});
  const condition = prediction.Condition;
  prediction.Condition = isTrackCondition(condition) ? condition.toLowerCase() : 'dry';
  const memory = saved.TargetMemory;
  if (memory && typeof memory === 'object' && !Array.isArray(memory)) {
    settings.TargetMemory = memory;
  }
  return settings;
}
