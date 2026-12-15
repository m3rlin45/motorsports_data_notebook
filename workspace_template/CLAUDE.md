# Notebooks (workspace_template/)

- `en/` is the source of truth: a change to an English notebook is also made in its `ja/` counterpart, translating only what changed.
- Translate markdown cells, code comments, printed and f-string text the user sees, plot titles and axis labels.
- Do not translate variable, function or class names, channel names (`GPS Latitude`, `BrakePress`, `PPS`), file paths, or DataFrame column names used in code.
- A translation correction from the user is applied to every `ja/*.ipynb`, added to the glossary if it is a standard term, and explained in the commit message.

## Glossary

Terms where a translator could reasonably choose otherwise; a term with one obvious katakana form is not listed.

| English | Japanese | Notes |
|---------|----------|-------|
| top laps / fastest laps | 上位ラップ | Plural, not the single fastest |
| apex | エイペックス | |
| acceleration zone | 加速ゾーン | |
| brake pressure | ブレーキ圧 | |
| bump (compression) | バンプ（圧縮） | |
| rebound (extension) | リバウンド（伸長） | |
| lateral G | 横G | |
| inline G / longitudinal G | 縦G | |
| throttle acceptance | アクセル踏み込み点 | Add the reference (英語: Throttle Acceptance / スロットルアクセプタンス) |
| consistency | 一貫性 | |
| deviation | 偏差 | |
| channel | チャンネル | |
| timebase | 時間軸 | |
| friction (suspension) | 摩擦 | Not フリクション |
