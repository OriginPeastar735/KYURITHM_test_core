# KYURITHM — Claude 向けメモ

専用タッチセンサー（左斜面8・底面16・右斜面8 = 32レーン）で遊ぶ音楽ゲーム。Unity 6000.6.5f1（URP）＋ C#。個人・サークルでの制作。
ゲームの仕様（ノーツ・判定・スコア・操作・曲データの置き方）は [README.md](README.md) を読む。
コントローラー（Arduino）と譜面エディタの決まりは `.claude/rules/` にあり、関係するファイルを読んだときに読み込まれる。

## このプロジェクトの決まり

- コードのコメントは日本語。今のコードと同じく、行末の `//` で「何のためか」を短く書く
- コミットメッセージは日本語で、版名から始めて何が変わったかを並べる（例: `γ版: 〇〇の追加、△△の修正`）
- バージョン番号（`ProjectSettings/ProjectSettings.asset` の `bundleVersion`）は、プッシュのたびに上げる。整数部分は版のギリシャ文字の順（α=0, β=1, γ=2, δ=3 … ωまで）、小数部分はその版でのプッシュ回数（初公開は `.0`、その後1回プッシュするごとに +1。例: δ版の2回目の更新なら `3.2`）。コミットメッセージの版名と合わせる
- 確認用のテストファイル（テスト譜面、テスト用スクリプトなど）は作ってよい
- 曲データ（`Assets/StreamingAssets/Songs/`）は Google Drive で管理していて git には入れない。譜面の作成・修正は頼まれない限りしない
- Claude は Unity を動かせない。変更後の確認手順は「どのシーンを開いて再生し、何を押すと何が起きれば成功か」で書く

## Unity で気をつけること

- **シーン（`.unity`）・プレハブ（`.prefab`）・`.asset`・`.mat` をテキストで直接書き換えない。** Inspector での操作が必要なときは、手順（どのオブジェクトの、どのコンポーネントの、どの欄を何にする）を伝える。共同開発でシーンが衝突しやすいので、なるべくコード側で済ませる
- 新しいスクリプトを作ったら「Unity を開いて読み込ませ、Unity が作る `.meta` も一緒にコミットする」と伝える
- アセットの移動・名前変更は Unity 上で行ってもらう（`.meta` の対応が崩れるため）
- `Library/` `Temp/` `Logs/` `UserSettings/`、`*.csproj` `*.slnx`（Unity が自動で作る）、`output_*`（ビルド）は触らない
- 入力は **旧 Input Manager**（`Input.GetKey` など）。新しい Input System のコードは書かない
- コンパイルエラーは、VS Code の診断（getDiagnostics）が使えればそれで確かめる

## コードの勘所（`Assets/Scripts/`）

### シーンとデータ

```
Opening → MusicSelect → Play（曲が終わると同じシーン内でリザルト）
            ↑__________________|  を3曲（PlaySession.MaxTracks）くり返す
          → Result（3曲分のまとめ） → Ending → Opening
Opening からチュートリアルを選ぶと Play（PlaySession.IsTutorial）→ MusicSelect
```

- シーン切り替えは必ず `SceneLoader.ChangeScene` / `PreloadScene` を使う。`GameScene` の名前は Unity のシーン名と同じにする
- シーンをまたぐデータはすべて static の `PlaySession` に置く
- ハイスコア（`HighScoreStore`）は筐体の記録としてファイル（`highscores.json`）に保存する。目印は `DifficultyData.chartId`（曲名|作曲者|難易度）。今後 Web サイトと連携してプレイヤーごとにスコアを保存する予定（今はログインが無く、`PlaySession.PlayerName` は「ゲスト」固定・`PlayerId` は空）。ログインしたプレイヤーの結果はプレイを終えたときにまとめて送る方針で、今は送る分を `pending_uploads.json` にためる所まで。スコアの保存・読み出しは `HighScoreStore` を通す
- プレイヤーが替わるときに戻すもの（設定・曲数・結果）は `PlaySession.EndSession` に集める。戻す処理をほかの場所に書かない
- 筐体ごとの調整（画面の大きさ・位置、タイミング）は `DisplayFit` が `display_fit.json` に保存する。プレイヤーの「楽曲タイミング」（`PlaySession.SongOffsetMs`）はそれに足して使う
- 設定項目を増やしたら `PlayPreset` の `Capture` / `Apply` と各プリセットにも足す
- 譜面エディタのプレビュー（WebGL 版）は Play シーンだけを使う（`PlaySession.IsPreview`。譜面・楽曲・設定は `PreviewBridge` が受け取る）。プレビュー中はリザルトに進まず、ファイルにも保存しない。Play シーンで使うコードに、ファイルの読み書き・シリアル通信・スレッド・パソコンのフォントを足すときは、WebGL で動かないので `IsPreview` か `#if` で外す。書き出しはメニュー「KYURITHM → プレビュー → 書き出す」
- プレビューでは再生速度が変わる（`MusicManager.Rate`）。`CurrentPlayTime` は曲の時刻のまま進み方だけが遅くなるので、実際の時間（音の遅れなど）を曲の時刻に足し引きするときは `Rate` を掛ける
- 設定項目を増やしたら、エディタのプレビューの設定（`js/settings.js` の `getPreviewGameSettings`）と `PreviewBridge.ApplySettings` にも足す

### 入力と判定

- 入力は `InputManager` だけを通して読む（`laneDown` / `laneHeld` / `laneUp`）。判定やメニューから `Input` やシリアルを直接読まない
- 判定は、入力を受け取った時刻（`Stopwatch.GetTimestamp()`）を `MusicManager.ToPlayTime` で曲の時刻に直して行う。**判定にフレームの時刻（`Time.time` など）を使わない**
- 実行順 `MusicManager`（-110）→ `InputManager`（-100）→ `JudgeManager` を崩さない
- 「何か押したら進む」画面は `InputManager.AnyPressed()` を使う（ファンクションキーでは進まない）

### 運営用キー

F1: 入力元の切り替え ／ F5: センサーリセット（どのシーンでも効く） ／ F8: オープニングでテスト譜面（`Songs/test`）の表示を切り替え ／ F9: オープニングで画面合わせ・タイミング合わせ ／ F12: 全スキップ（どのシーンからでもタイトルへ戻る。`SceneLoader.ReturnToTitle`）

運営用の操作を増やすときはファンクションキーに割り当て、実行したら `Notice.Show(...)` で画面に知らせる。

### UI

UI はシーンに置かず、`UIUtil`（`CreateCanvas` / `CreateText` / `CreateImage` / `Place` など）でコードから作る（例: `MusicSelectView`、`Notice`）。新しい UI も同じやり方で作る。
