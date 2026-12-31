using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.Scripting;

//譜面エディタのプレビュー（ゲームのWebGL版）とのやりとり
//決まりはエディタの js/preview.js の先頭と合わせる（どちらかを変えたら、もう一方も直す）
//  エディタ → ゲーム: SendMessage("PreviewBridge", "StartPreview", JSON) ／ "StopPreview" ／ "PausePreview" ／ "ResumePreview" ／ "SetPreviewSpeed"（"25"〜"100"。流したまま変える）。JSONと速さ以外は""
//    JSON = { chart: 書き出しと同じ譜面, audioUrl: 楽曲のblob URL, audioName: 楽曲のファイル名, startTick, leadInTicks, settings }
//    曲と小節線はstartTickのleadInTicks手前から流し、ノーツはstartTickより後ろだけ出す
//  ゲーム → エディタ: window.kyurithmPreview.onEvent(type, json)（Plugins/WebGL/PreviewBridge.jslib）
//    ready（指示を受け付けられる）／ position（{ tick }: いまの位置）／ ended（曲が終わった）
//
//WebGL版では起動したときに作る。Unityエディタでは、メニューの「KYURITHM → プレビュー → エディタで試す」で再生したときだけ作る
//指示が来るたびにPlayシーンを読み直して、最初からやり直す（前の譜面や判定を残さない）
public class PreviewBridge : MonoBehaviour
{
    public const int ChartFormat = 2;//譜面形式の版。エディタの PREVIEW_CHART_FORMAT と合わせる（書き出すときに manifest.json に入れる）
    const float PositionInterval = 0.1f;//エディタに今の位置を知らせる間隔（秒）

#if UNITY_EDITOR
    public const string EditorTestKey = "KyurithmPreviewTest";//「エディタで試す」が置く指示（SessionState）
#endif

    public static PreviewRequest Current { get; private set; }//今遊んでいる指示。届くまでnull
    public static bool IsAuto => Current != null && Current.settings?.mode != "play";//オート（テストプレイ以外）
    public static float PlaybackRate { get; private set; } = 1f;//再生速度（1で普通の速さ）。MusicManagerが使う
    public static List<LaneKey> KeyboardKeys { get; private set; }//テストプレイのキー。nullならInputManagerのいつものキー

    //テストプレイの1キー分（KeyCodeと受け持つレーン）
    public struct LaneKey
    {
        public KeyCode keyCode;
        public int firstLane;
        public int laneCount;
    }

    static KeyCode retryKeyCode = KeyCode.None;//やり直しのキー（Shift+R）。エディタが受け取るので、ゲームではレーンとして押さない
    static bool retryNeedsShift;
    static bool endedSent;

    string pendingRequest;//起動してすぐに始める指示（エディタで試すとき）
    float positionTimer;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Boot()
    {
        //エディタの「再生」でstaticが残っていても、毎回ここから始める
        PlaySession.IsPreview = false;
        Current = null;
        KeyboardKeys = null;
        PlaybackRate = 1f;
        if (!ShouldBoot(out string editorTest)) return;

        PlaySession.IsPreview = true;
#if UNITY_WEBGL && !UNITY_EDITOR
        //ページ全体のキーを奪わない（エディタの入力欄で文字を打てるように）。ゲームの画面にフォーカスがある間だけキーを受け取る
        //WebGLInput はこのプロジェクトのスクリプトから直接見えないので、名前で探して設定する（見つからなければ何もしない）
        Type webGLInput = Type.GetType("UnityEngine.WebGLInput, UnityEngine.WebGLModule");
        webGLInput?.GetProperty("captureAllKeyboardInput")?.SetValue(null, false);
        //ふちのギザギザと、遠くの細い線が消えるのを防ぐ。書き出したゲームの中だけで変わり、プロジェクトの設定は変えない
        if (GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urp) urp.msaaSampleCount = 4;
#endif
        var host = new GameObject("PreviewBridge");//SendMessageはこの名前で届く
        DontDestroyOnLoad(host);
        host.AddComponent<PreviewBridge>().pendingRequest = editorTest;
    }

    static bool ShouldBoot(out string editorTest)
    {
        editorTest = null;
#if UNITY_EDITOR
        editorTest = UnityEditor.SessionState.GetString(EditorTestKey, "");
        UnityEditor.SessionState.EraseString(EditorTestKey);//次にふつうに再生したときはプレビューにしない
        return !string.IsNullOrEmpty(editorTest);
#elif UNITY_WEBGL
        return true;//WebGL版はプレビュー専用
#else
        return false;
#endif
    }

    void Start()
    {
        Send("ready", "{}");
        if (!string.IsNullOrEmpty(pendingRequest)) StartPreview(pendingRequest);
        pendingRequest = null;
    }

    //エディタから呼ばれる（SendMessage）。指示を受け取り、設定を入れてからPlaySceneを読み直す
    public void StartPreview(string json)
    {
        PreviewRequest request;
        try
        {
            request = JsonConvert.DeserializeObject<PreviewRequest>(json);
        }
        catch (Exception e)
        {
            Debug.LogError($"プレビューの指示を読めませんでした\n{e.Message}");
            return;
        }
        if (request == null || request.chart == null)
        {
            Debug.LogError("プレビューの指示に譜面がありません");
            return;
        }

        RemoveNotesBefore(request.chart, request.startTick);
        ApplySettings(request.settings);
        Current = request;
        endedSent = false;
        positionTimer = 0f;
        SceneLoader.ChangeScene(GameScene.Play);
    }

    //エディタから呼ばれる（SendMessage）。止めて、何も流れていないPlayシーンに戻す（曲を止める）
    public void StopPreview(string unused)
    {
        Current = null;
        SceneLoader.ChangeScene(GameScene.Play);
    }

    //エディタから呼ばれる（SendMessage）。一時停止・再開
    public void PausePreview(string unused) => SetPaused(true);
    public void ResumePreview(string unused) => SetPaused(false);

    //エディタから呼ばれる（SendMessage）。流したまま再生速度を変える
    public void SetPreviewSpeed(string percent)
    {
        if (!int.TryParse(percent, out int value)) return;
        PlaybackRate = ToRate(value);
        if (MusicManager.instance != null) MusicManager.instance.SetPreviewRate(PlaybackRate);
    }

    static float ToRate(int percent) => Mathf.Clamp(percent, 25, 100) / 100f;

    static void SetPaused(bool pause)
    {
        if (MusicManager.instance != null) MusicManager.instance.SetPreviewPaused(pause);
    }

    void Update()
    {
        //流している間だけ、今の位置（tick）をエディタに知らせる。プレビューを閉じたら、エディタがその位置へ動く
        if (Current == null || MusicManager.instance == null || NoteManager.instance == null) return;
        positionTimer += Time.unscaledDeltaTime;
        if (positionTimer < PositionInterval) return;
        positionTimer = 0f;
        float tick = NoteManager.instance.PlayTimeToTick(MusicManager.instance.CurrentPlayTime);
        Send("position", "{\"tick\":" + Mathf.RoundToInt(tick) + "}");
    }

    //曲が終わった（GameManagerがリザルトの代わりに呼ぶ）
    public static void NotifyEnded()
    {
        if (endedSent) return;
        endedSent = true;
        Send("ended", "{}");
    }

    //テストプレイで、このキーがやり直し（Shift+R）として押されているか。そのときはレーンを押したことにしない
    public static bool IsRetryChord(KeyCode key)
    {
        if (key != retryKeyCode) return false;
        return !retryNeedsShift || Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
    }

    // ===== 指示の中身 =====

    //開始位置より前のノーツは出さない（途中から始めたとき、過ぎたノーツがMISSにならないように）
    //開始位置より前に始まるslideは、途中で切らずに全部外す（分岐の子も、始まる位置で同じく判断する）。BPM・拍子の線は残す
    static void RemoveNotesBefore(ChartData chart, float startTick)
    {
        if (chart.notes == null || startTick <= 0f) return;
        chart.notes.RemoveAll(note =>
        {
            if (note == null) return true;
            if (note.type == "tap" || note.type == "hold") return note.tick < startTick;
            if (note.type == "slide")
            {
                float first = note.sections != null && note.sections.Count > 0 && note.sections[0]?.from != null ? note.sections[0].from.tick : note.tick;
                return first < startTick;
            }
            return false;
        });
    }

    //エディタのプレビューの設定（js/settings.js の getPreviewGameSettings）を、選曲画面の設定と同じ場所（PlaySession）に入れる
    static void ApplySettings(PreviewSettings settings)
    {
        KeyboardKeys = null;
        retryKeyCode = KeyCode.None;
        PlaybackRate = 1f;
        if (settings == null) return;

        PlaybackRate = ToRate(settings.speedPercent);

        PlaySession.HiSpeed = Mathf.Clamp(settings.hiSpeed, 1f, 10f);
        PlaySession.SongOffsetMs = settings.songOffsetMs;
        PlaySession.JudgeOffsetMs = settings.judgeOffsetMs;

        PreviewDisplay d = settings.display;
        if (d != null)
        {
            PlaySession.ShowFastLate = d.showFastLate;
            PlaySession.TapSoundVolumePercent = Mathf.Clamp(d.tapSoundVolume, 0, 100);
            if (Enum.TryParse(d.comboPosition, out ComboPosition combo)) PlaySession.ComboPosition = combo;
            PlaySession.ShowBarLines = d.showBarLines;
            PlaySession.BackgroundBrightnessPercent = Mathf.Clamp(d.backgroundBrightness, 0, 100);
            PlaySession.WallPercent = Mathf.Clamp(d.wall, 0, 100);
            PlaySession.LaneOpacityPercent = Mathf.Clamp(d.laneOpacity, 0, 100);
            PlaySession.LineDivision = Mathf.Max(0, d.lineDivision);
            PlaySession.LineOpacityPercent = Mathf.Clamp(d.lineOpacity, 0, 100);
            PlaySession.KeyBeamPercent = Mathf.Clamp(d.keyBeam, 0, 100);
            PlaySession.NoteThicknessPercent = Mathf.Clamp(d.noteThickness, 10, 100);
        }

        PreviewInput input = settings.input;
        if (input?.keys != null)
        {
            KeyboardKeys = new List<LaneKey>();
            foreach (PreviewKey key in input.keys)
            {
                KeyCode keyCode = ToKeyCode(key?.code);
                if (keyCode == KeyCode.None)
                {
                    Debug.LogWarning($"プレビュー: このキーはゲームで使えません: {key?.code}");
                    continue;
                }
                KeyboardKeys.Add(new LaneKey { keyCode = keyCode, firstLane = key.firstLane, laneCount = key.laneCount });
            }
        }
        if (input?.retryKey != null)
        {
            retryKeyCode = ToKeyCode(input.retryKey.code);
            retryNeedsShift = input.retryKey.shift;
        }
    }

    //ブラウザのキーの名前（KeyboardEvent.code。キーボードの配列に左右されない）を、UnityのKeyCodeに直す。使えないキーはNone
    public static KeyCode ToKeyCode(string code)
    {
        if (string.IsNullOrEmpty(code)) return KeyCode.None;
        if (code.Length == 4 && code.StartsWith("Key") && char.IsLetter(code[3])) return KeyCode.A + (char.ToUpperInvariant(code[3]) - 'A');
        if (code.Length == 6 && code.StartsWith("Digit") && char.IsDigit(code[5])) return KeyCode.Alpha0 + (code[5] - '0');
        if (code.Length == 7 && code.StartsWith("Numpad") && char.IsDigit(code[6])) return KeyCode.Keypad0 + (code[6] - '0');
        switch (code)
        {
            case "Semicolon": return KeyCode.Semicolon;
            case "Quote": return KeyCode.Quote;
            case "Comma": return KeyCode.Comma;
            case "Period": return KeyCode.Period;
            case "Slash": return KeyCode.Slash;
            case "Backslash": return KeyCode.Backslash;
            case "BracketLeft": return KeyCode.LeftBracket;
            case "BracketRight": return KeyCode.RightBracket;
            case "Minus": return KeyCode.Minus;
            case "Equal": return KeyCode.Equals;
            case "Backquote": return KeyCode.BackQuote;
            case "Space": return KeyCode.Space;
            case "Enter": return KeyCode.Return;
            case "Tab": return KeyCode.Tab;
            case "ShiftLeft": return KeyCode.LeftShift;
            case "ShiftRight": return KeyCode.RightShift;
            case "ControlLeft": return KeyCode.LeftControl;
            case "ControlRight": return KeyCode.RightControl;
            case "AltLeft": return KeyCode.LeftAlt;
            case "AltRight": return KeyCode.RightAlt;
            case "ArrowLeft": return KeyCode.LeftArrow;
            case "ArrowRight": return KeyCode.RightArrow;
            case "ArrowUp": return KeyCode.UpArrow;
            case "ArrowDown": return KeyCode.DownArrow;
            default: return KeyCode.None;
        }
    }

    // ===== エディタへ知らせる =====
#if UNITY_WEBGL && !UNITY_EDITOR
    [DllImport("__Internal")]
    static extern void KyurithmPreviewEvent(string type, string json);//Plugins/WebGL/PreviewBridge.jslib
#endif

    static void Send(string type, string json)
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        KyurithmPreviewEvent(type, json);
#else
        if (type != "position") Debug.Log($"プレビュー: {type} {json}");//エディタで試すときはログに出すだけ
#endif
    }
}

// ===== エディタから届く指示の形（js/preview.js の buildPreviewRequest と js/settings.js の getPreviewGameSettings） =====
//WebGL版はIL2CPPで不要なコードが削られるので、JSONで作る型は消さないよう印を付ける（Assets/link.xml でもまとめて残している）
[Preserve]
public class PreviewRequest
{
    public ChartData chart;
    public string audioUrl;//楽曲のURL（WebGL版はblob URL）。Unityエディタで試すときはファイルのパス
    public string audioName;//楽曲のファイル名（拡張子で音源の種類を決める）
    public float startTick;//ここから始める
    public float leadInTicks;//始める前に待つ長さ（tick。基本BPMで数える）
    public PreviewSettings settings;
}

[Preserve]
public class PreviewSettings
{
    public string mode = "auto";//"auto" | "play"
    public int speedPercent = 100;//再生速度(%)
    public float hiSpeed = 5f;
    public int songOffsetMs;
    public int judgeOffsetMs;
    public PreviewDisplay display;//nullなら今の設定のまま
    public PreviewInput input;//nullならいつものキー（A S D F J K L ;）
}

[Preserve]
public class PreviewDisplay
{
    public bool showFastLate = true;
    public int tapSoundVolume = 100;
    public string comboPosition = "Middle";
    public bool showBarLines = true;
    public int backgroundBrightness = 70;
    public int wall;
    public int laneOpacity = 90;
    public int lineDivision = 4;
    public int lineOpacity = 50;
    public int keyBeam = 30;
    public int noteThickness = 100;
}

[Preserve]
public class PreviewInput
{
    public int laneCount;
    public int division;
    public List<PreviewKey> keys;//keys[k] がレーン firstLane から laneCount 本を受け持つ
    public PreviewRetryKey retryKey;
}

[Preserve]
public class PreviewKey
{
    public string code;//KeyboardEvent.code（例: KeyA / Semicolon）
    public int firstLane;
    public int laneCount;
}

[Preserve]
public class PreviewRetryKey
{
    public string code;
    public bool shift;
}
