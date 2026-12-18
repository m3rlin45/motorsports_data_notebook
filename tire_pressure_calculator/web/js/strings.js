// UI strings for the web app. Kept byte-for-byte in sync with the .NET
// heads' Core/Localization/strings.json — web/tests/strings.test.mjs fails
// if the two ever drift.

export const STRINGS = {
  en: {
    LanguageLabel: 'Lang:',
    LanguageAuto: 'Auto',
    LanguageEnglish: 'English',
    LanguageJapanese: '日本語',
    ModeLabel: 'Mode:',
    ModeManual: 'Manual',
    ModePrediction: 'Circuit Prediction',
    ModelUnavailable: ' (tire model unavailable on this build)',
    CurrentTemp: 'Current °C',
    TargetTempCorr: 'Target °C (Corr. °C)',
    PredictedHotTemp: 'Predicted hot °C',
    TargetBar: 'Target bar',
    SetCold: 'Set Cold:',
    ResetButton: 'Reset to Defaults',
    Track: 'Track',
    Car: 'Car',
    Condition: 'Condition',
    LapWithinStint: 'Lap within stint',
    Ambient: 'Ambient °C',
    CloudCover: 'Cloud cover %',
    TargetLapTime: 'Target lap time',
    Compound: 'Tire',
    ConditionDry: 'Dry',
    ConditionWet: 'Wet',
    ConditionHint: 'Wet: raining, or rain stopped within about the last 2–3 daylight hours (spray, standing water). Otherwise Dry, even if the track still looks dark.',
    TempAdjustZero: 'Temp adjust: 0%',
    TempAdjustFormat: 'Temp adjust: {0}%',
    PredictedHotPrefix: 'Predicted hot',
    LastUpdatedFormat: 'Model data: {0}',
    PreviewButton: 'Preview',
    SetupButton: 'Setup',
    ChartLapAxis: 'Lap',
    ChartOutLap: 'Out',
    GsiAttribution: 'Source: GSI Tiles (elevation tiles, Fundamental Geospatial Data digital elevation model), Geospatial Information Authority of Japan; processed by this project.',
    PaceOutsideSupport: 'Lap time outside this car\'s logged pace here: less certain',
    PaceNoSolution: 'Faster than the car\'s limit allows: answered at the simulated fastest lap',
    NoPrediction: 'No prediction: the simulation does not cover this car at this circuit in this condition',
  },
  ja: {
    LanguageLabel: '言語:',
    LanguageAuto: '自動',
    LanguageEnglish: 'English',
    LanguageJapanese: '日本語',
    ModeLabel: 'モード:',
    ModeManual: '手動',
    ModePrediction: '予測モード',
    ModelUnavailable: '（このビルドではタイヤモデルを利用できません）',
    CurrentTemp: '冷間 °C',
    TargetTempCorr: '温間 °C（補正後 °C）',
    PredictedHotTemp: '予測温間 °C',
    TargetBar: '温間 bar',
    SetCold: '冷間設定:',
    ResetButton: 'デフォルトに戻す',
    Track: 'サーキット',
    Car: '車両',
    Condition: 'コンディション',
    LapWithinStint: 'スティント周回',
    Ambient: '外気温 °C',
    CloudCover: '雲量 %',
    TargetLapTime: '目標ラップタイム',
    Compound: 'タイヤ',
    ConditionDry: 'ドライ',
    ConditionWet: 'ウェット',
    ConditionHint: 'ウェット：雨が降っている、または日中に雨が止んでから2〜3時間以内（水しぶき、水たまりがある）。それ以外はドライ（路面が黒く見えても）。',
    TempAdjustZero: '温度補正: 0%',
    TempAdjustFormat: '温度補正: {0}%',
    PredictedHotPrefix: '予測温間',
    LastUpdatedFormat: 'モデルデータ: {0}',
    PreviewButton: 'プレビュー',
    SetupButton: 'セットアップ',
    ChartLapAxis: 'ラップ',
    ChartOutLap: 'アウト',
    GsiAttribution: '出典：国土地理院ウェブサイト（地理院タイル：https://maps.gsi.go.jp/development/ichiran.html）「地理院タイル（標高タイル（基盤地図情報数値標高モデル））を加工して作成」',
    PaceOutsideSupport: 'この車両の記録されたペースの範囲外のラップタイム：参考値',
    PaceNoSolution: '車両の限界より速いラップタイム：シミュレーションの最速ラップで予測',
    NoPrediction: '予測なし：この車両・サーキット・コンディションはシミュレーションの対象外です',
  },
};

export const SUPPORTED_LANGUAGES = ['en', 'ja'];
export const FALLBACK_LANGUAGE = 'en';

// Resolve a user preference ("auto"/"en"/"ja") to an effective language.
export function resolveLanguage(preference, navigatorLanguage) {
  let pref = preference;
  if (!pref || pref === 'auto') pref = (navigatorLanguage || 'en').slice(0, 2).toLowerCase();
  return SUPPORTED_LANGUAGES.includes(pref) ? pref : FALLBACK_LANGUAGE;
}
