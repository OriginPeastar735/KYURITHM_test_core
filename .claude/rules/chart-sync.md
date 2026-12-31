---
paths:
  - "Assets/Scripts/GamePlay/**"
  - "Assets/Scripts/Core/SongLibrary.cs"
  - "Assets/Scripts/Core/PreviewBridge.cs"
  - "Assets/Resources/**/*.json"
---
# 譜面エディタと合わせておくもの

譜面エディタ（別リポジトリ `C:\Users\tsuku\WebSite\KYURITHM-ChartEditor`、エディタ本体は `index.html`。GitHub Pages で公開）の出力 JSON をゲームがそのまま読む。JSON の形式（`meta` と `notes`、1小節 = 1920tick、1拍 = 480tick、`lane` 0〜31 と `width`）はエディタの出力が正。

次をゲームとエディタでそろえる。**どちらかを変えたら、もう一方と、エディタの `SPEC` コマンドの説明（`NOTE_SPECS`）も直す。**

- 総ノーツ数の数え方（エディタの `getNoteCounts` → `meta.totalNotes`。ゲームは `NoteManager` で自分の数え方と比べて警告を出す）
- スライドの判定間隔（その位置の BPM で決まる）・曲がり方（直線・内曲がり・外曲がり）・分岐（付き先の `parentMidId` は中間の id か、親の始点・終点の `"start"` / `"end"`。接続点は親の点として判定する）
- 判定なしの中間（`noJudge`。表示・判定・音・ノーツ数なし。一定間隔の判定点を数え直さない。エディタの `getSlideJudgePoints` とゲームの `NoteManager.SlideCheckpointTicks`）
- なくした始点・終点（`sections` の先頭の `from`・最後の `to` の `noJudge`。表示・判定・音・ノーツ数なし。間隔はなくした始点からも数える。エディタの `getSlideJudgePoints` とゲームの `NoteManager.CreateSlide`）
- スライドの判定点の位置（エディタの `JUDGE` コマンド = `formatSlideJudgeReport`）
- BPM 変更の扱い（ノーツが来る秒だけが変わり、流れる速さは一定）
- 拍子変更の扱い（線の位置から新しい小節が始まる。小節線の位置だけが変わる。エディタの `forEachBar` とゲームの `NoteManager.BarStartTicks`）
- 小節番号の数え方（tick 0 の小節が 1。プレビューの小節線の両端に出す。エディタの `forEachBar` とゲームの `NoteManager.CreateBarLines`）
- ノーツの見た目（色・太さ・角の丸み・縁。エディタの `NOTE_COLORS` / `NOTE_STYLE` とゲームのマテリアル・`NoteManager`）とノーツ音（エディタの `NOTE_VOICES` とゲームの `TapSound`）
- ノーツの位置と帯の幅（ノーツは中心が時刻の位置。帯の幅はノーツの幅と同じ。エディタの `draw` とゲームの `Note` / `Hold` / `LongNote`）
- プレビューのやりとり（エディタの `js/preview.js` の先頭の決まりと、ゲームの `PreviewBridge`。指示の JSON・設定の形・知らせの種類）。譜面の形を変えたら、エディタの `PREVIEW_CHART_FORMAT` とゲームの `PreviewBridge.ChartFormat` を一緒に上げる

エディタを直すときは、そのリポジトリの `CLAUDE.md` に従う（push すると公開中のサイトが変わる）。このリポジトリにエディタのコピーを持ち込まない。
