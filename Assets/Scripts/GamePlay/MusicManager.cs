using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;
using Stopwatch = System.Diagnostics.Stopwatch;

//曲の再生と、曲の再生時間(CurrentPlayTime)の管理
//再生時間はdspTime（音の時計）が基準。ただしdspTimeはオーディオのバッファ単位（数ms）でしか進まないので、
//Stopwatchの経過時間を少しずつdspTimeに寄せて、なめらかで音とずれない時計にしている
[DefaultExecutionOrder(-110)]//InputManagerより先に、このフレームの再生時間を決めておく（入力の時刻を曲の時刻に直す基準になる）
public class MusicManager : MonoBehaviour
{
    public static MusicManager instance;
    public float CurrentPlayTime;//曲の再生時間（秒）。再生前はマイナス
    public AudioClip shiningStar;//選曲画面を通らずに起動したときや、音源が読めなかったときに流す曲
    private AudioSource audioSource;

    private double dspStartTime;
    private long startTimestamp;//dspStartTimeに当たるStopwatchの値
    private long frameTimestamp;//このフレームでCurrentPlayTimeを決めたときのStopwatchの値
    private double clockCorrection;//Stopwatchの経過時間をdspTimeに合わせるための補正(秒)
    private const double ClockFollowRate = 0.05;//1フレームでdspTimeとの差の何割を詰めるか（小さいほどなめらか）
    private const double ClockSnapSeconds = 0.05;//これ以上ずれたら一気に合わせる（処理落ちやウィンドウ操作で止まった場合など）
    public float startDelay = 1.0f;//曲が始まるまでの待ち秒（曲の時刻で数える）
    private float startPosition;//曲の何秒目から再生するか。普段は0（プレビューで途中から始めるときだけ変える）
    private bool isPlaying = false;
    private bool audioReady = true;//StreamingAssetsの音源を読み込み中はfalse

    //曲を再生してよいか（音源の読み込みが終わっていて、楽曲紹介も終わっている。プレビューはエディタから指示が来てから）
    private bool CanStart => audioReady && !PlaySession.WaitingForIntro && (!PlaySession.IsPreview || PreviewBridge.Current != null);

    //再生速度（1で普通の速さ）。プレビューでだけ変わる。曲の音の高さも一緒に変わる
    //CurrentPlayTimeは曲の時刻なので、実際の1秒でRate秒ぶん進む
    public float Rate { get; private set; } = 1f;

    //楽曲タイミングの調整(曲の秒)。筐体の調整＋選曲画面の設定。+にするとノーツの到着と判定が遅れる（音が遅れて聞こえる環境向け）
    //音の遅れは実際の時間で決まるので、再生速度を掛けて曲の時間に直す
    private float TimingOffset => (DisplayFit.Current.songOffsetMs + PlaySession.SongOffsetMs) / 1000f * Rate;

    //曲を最後まで再生し終えたか（リザルトを出すタイミングに使う）
    //再生予約したdspTimeから曲の長さが過ぎたらtrue。音源が無い場合は曲の長さが分からないのでtrue（ノーツの終わりで判断する）
    public bool IsSongFinished
    {
        get
        {
            if (!isPlaying) return false;
            if (audioSource.clip == null) return true;
            return AudioSettings.dspTime >= dspStartTime + (audioSource.clip.length - startPosition) / Rate;
        }
    }

    void Awake()
    {
        if (instance == null)
        {
            instance = this;
        }
        if (PlaySession.IsPreview) Rate = PreviewBridge.PlaybackRate;
    }

    void Start()
    {
        audioSource = gameObject.GetComponent<AudioSource>();
        audioSource.pitch = Rate;
        //チュートリアルでは曲を流さず、時計だけ進める。プレビューは代わりの曲を流さない（エディタの楽曲を使う）
        audioSource.clip = PlaySession.IsTutorial || PlaySession.IsPreview ? null : shiningStar;
        //再生前はノーツを曲が始まるstartDelay秒前の位置に置いておく
        CurrentPlayTime = startPosition - startDelay - TimingOffset;
        if (PlaySession.IsPreview)
        {
            //プレビューはエディタから届いた楽曲（WebGL版ではblob URL、Unityエディタで試すときはファイルのパス）
            PreviewRequest request = PreviewBridge.Current;
            if (request != null && !string.IsNullOrEmpty(request.audioUrl)) StartCoroutine(LoadAudio(request.audioUrl, request.audioName));
        }
        //選曲画面で選んだ曲の音源をStreamingAssetsから読み込む（楽曲紹介を出している間に読み終わる）
        else if (!string.IsNullOrEmpty(PlaySession.AudioPath)) StartCoroutine(LoadAudio(PlaySession.AudioPath, PlaySession.AudioPath));
        //再生はUpdateで始める（GameManagerが譜面を読んでSetStartDelayで待ち時間を決めてから始めるため）
        //選曲画面の楽曲紹介が出ている間は、紹介が終わるまで再生を待つ
    }

    //fileName: 音源の種類（拡張子）を決めるための名前。blob URLには拡張子が無いので、プレビューではエディタが渡すファイル名を使う
    IEnumerator LoadAudio(string path, string fileName)
    {
        audioReady = false;
        using (var request = UnityWebRequestMultimedia.GetAudioClip(ToUrl(path), AudioTypeOf(fileName ?? path)))
        {
            yield return request.SendWebRequest();
            if (request.result == UnityWebRequest.Result.Success)
            {
                audioSource.clip = DownloadHandlerAudioClip.GetContent(request);
            }
            else
            {
                string fallback = PlaySession.IsPreview ? "曲なしで進めます" : "代わりの曲を流します";
                Debug.LogWarning($"音源を読み込めませんでした。{fallback}: {path}\n{request.error}");
            }
        }
        audioReady = true;
    }

    //ファイルのパスはURLに直す。blob:やhttp(s)://のURLはそのまま使う
    static string ToUrl(string path)
    {
        if (path.StartsWith("blob:") || path.Contains("://")) return path;
        return new Uri(path).AbsoluteUri;
    }

    public static AudioType AudioTypeOf(string path)
    {
        if (string.IsNullOrEmpty(path)) return AudioType.UNKNOWN;
        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".mp3": return AudioType.MPEG;
            case ".ogg": return AudioType.OGGVORBIS;
            case ".wav": return AudioType.WAV;
            default: return AudioType.UNKNOWN;
        }
    }

    //Stopwatch.GetTimestamp()で取った時刻が、曲の再生時間で何秒か（入力を押した時刻の判定に使う）
    public float ToPlayTime(long timestamp)
    {
        if (paused) return CurrentPlayTime;//止めている間はいつ押しても今の時刻
        return CurrentPlayTime + (float)((timestamp - frameTimestamp) / (double)Stopwatch.Frequency) * Rate;
    }

    //ToPlayTimeの逆。曲の再生時間playTimeに当たるStopwatchの値（オートプレイで、ノーツのちょうどの時刻に押したことにするのに使う）
    public long ToTimestamp(float playTime)
    {
        return frameTimestamp + (long)((playTime - CurrentPlayTime) / Rate * (double)Stopwatch.Frequency);
    }

    //曲の何秒目から再生するか（プレビューで途中から始めるとき。再生を始める前だけ）。マイナスなら、その分だけ曲の頭を遅らせる
    public void SetStartPosition(float seconds)
    {
        if (isPlaying) return;
        startPosition = seconds;
        CurrentPlayTime = startPosition - startDelay - TimingOffset;
    }

    //曲が始まるまでの待ち時間を、今より長ければ延ばす（再生を始める前だけ）
    public void SetStartDelay(float seconds)
    {
        if (isPlaying || seconds <= startDelay) return;
        startDelay = seconds;
        CurrentPlayTime = startPosition - startDelay - TimingOffset;
    }

    private bool paused;
    private long pauseTimestamp;//止めたときのStopwatchの値
    private double pauseDspTime;//止めたときのdspTime

    //時計を止める・動かす。チュートリアル（曲を流さない）で、ノーツを判定ラインに止めて入力を待つのに使う
    //止めている間CurrentPlayTimeは変わらず、動かすと止めたところから続く。曲を流しているときは音が止まらないので使わない
    public void SetPaused(bool pause)
    {
        if (pause == paused) return;
        paused = pause;
        if (pause)
        {
            pauseTimestamp = Stopwatch.GetTimestamp();
            pauseDspTime = AudioSettings.dspTime;
        }
        else
        {
            //止めていた時間だけ、開始の時刻を後ろへずらす
            startTimestamp += Stopwatch.GetTimestamp() - pauseTimestamp;
            dspStartTime += AudioSettings.dspTime - pauseDspTime;
        }
    }

    //プレビューの一時停止。時計と一緒に曲も止め、再開したら止めた所から鳴らし直す
    public void SetPreviewPaused(bool pause)
    {
        if (!isPlaying || pause == paused) return;
        SetPaused(pause);
        if (pause) audioSource.Stop();
        else ScheduleAudio(AudioSettings.dspTime + ResumeMargin);
    }

    //プレビューの再生速度を変える。流しているときは、今の位置から新しい速さで続ける
    public void SetPreviewRate(float rate)
    {
        if (rate == Rate) return;
        if (isPlaying)
        {
            //今の位置を新しい開始位置にして、時計をここから数え直す（止めている間は、止めた位置のまま）
            long now = Stopwatch.GetTimestamp();
            double elapsed = ((paused ? pauseTimestamp : now) - startTimestamp) / (double)Stopwatch.Frequency + clockCorrection;
            startPosition += (float)(elapsed * Rate);
            startTimestamp = pauseTimestamp = now;
            dspStartTime = pauseDspTime = AudioSettings.dspTime;
            clockCorrection = 0;
        }
        Rate = rate;
        audioSource.pitch = rate;
        if (!isPlaying) CurrentPlayTime = startPosition - startDelay - TimingOffset;
        else if (!paused)
        {
            audioSource.Stop();
            ScheduleAudio(AudioSettings.dspTime + ResumeMargin);
        }
    }

    private const double ResumeMargin = 0.1;//再開してから曲を鳴らすまでの余裕（秒）。予約が間に合うように

    void StartMusic()
    {
        double delay = startDelay / Rate;//startDelayは曲の秒なので、実際に待つ秒に直す
        dspStartTime = AudioSettings.dspTime + delay;
        startTimestamp = Stopwatch.GetTimestamp() + (long)(delay * Stopwatch.Frequency);
        clockCorrection = 0;
        ScheduleAudio(dspStartTime);
        isPlaying = true;
    }

    //dspTimeがdspAtのときに曲のちょうどの位置が鳴るよう予約する（dspは精度のいいタイマー）
    //その時点が曲の頭より前なら、その分だけ遅らせて頭から鳴らす
    void ScheduleAudio(double dspAt)
    {
        AudioClip clip = audioSource.clip;
        float songTime = (float)((dspAt - dspStartTime) * Rate) + startPosition;
        if (clip == null || songTime >= clip.length) return;
        if (songTime > 0f)
        {
            audioSource.time = songTime;
            audioSource.PlayScheduled(dspAt);
        }
        else
        {
            audioSource.time = 0f;
            audioSource.PlayScheduled(dspAt - songTime / Rate);
        }
    }

    void Update()
    {
        frameTimestamp = Stopwatch.GetTimestamp();
        if (!isPlaying)
        {
            if (CanStart) StartMusic();
            return;
        }
        if (paused) return;

        //現在のplayTime = 再生開始からの経過時間（Stopwatchで測り、dspTimeとの差を少しずつ補正する）
        //再生前はマイナスの値になり、再生されると0から始まる
        double elapsed = (frameTimestamp - startTimestamp) / (double)Stopwatch.Frequency;
        double error = (AudioSettings.dspTime - dspStartTime) - (elapsed + clockCorrection);
        clockCorrection += Math.Abs(error) > ClockSnapSeconds ? error : error * ClockFollowRate;
        CurrentPlayTime = (float)((elapsed + clockCorrection) * Rate) + startPosition - TimingOffset;
    }
}
