import { isTrackCondition, adjustedHotTempC, cornerColdPressureBar, roundTo } from './model.js';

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

// Retain unsupported saved selections so a user sees which cell cannot
// be predicted and can explicitly choose a supported track or car.
export function modelSelection(values, saved) {
  const value = saved || values[0] || null;
  const options = values.map((v) => ({ value: v, label: v }));
  if (value && !values.includes(value)) {
    options.push({ value, label: value, disabled: true });
  }
  return { value, options };
}

export function cornerPressureForMode(predictionMode, prediction, corner, adjustPercent) {
  if (predictionMode) {
    return prediction ? roundTo(prediction.coldPressureBar, 3) : null;
  }
  return cornerColdPressureBar(corner.TargetHotPressure,
    adjustedHotTempC(corner.TargetHotTemp, adjustPercent), corner.CurrentTemp);
}
