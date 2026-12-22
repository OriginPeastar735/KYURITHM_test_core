using System.Collections;
using System.Collections.Generic;
using JetBrains.Annotations;
using UnityEngine;

public enum LongNoteState
{
    None, Holding, Finished
}

//slideのセクションの曲がり方
public enum SlideCurve
{
    Linear,//一定の速さで移動
    In,//in_curve：始点側で大きく動き、終点に近づくほどゆっくり
    Out//out_curve：始点側はゆっくり、終点に近づくほど大きく動く
}

//slideの1セクション分（from→to）を表すノーツ
public class LongNote : MonoBehaviour
{
    public LongNoteState state = LongNoteState.None;//このロングノーツの現在の状態を示す
    public float startBar;//始点の小節位置
    public float scrollSpeed = 1000f;//1小節あたりに進む距離（NoteManagerがハイスピードから設定する）
    public float startExpectedTime;//始点が判定ラインに来る時刻（曲の再生時間、秒）
    public float endExpectedTime;//終点が判定ラインに来る時刻（曲の再生時間、秒）
    //これより前に押した入力では始点を判定しない時刻（Note.earliestPressTimeと同じ）
    [System.NonSerialized] public float earliestPressTime = float.NegativeInfinity;
    private float presentBar;//楽曲の現在の小節位置
    private float endBar;//終点の小節位置
    public float endZ;//終点のz座標
    public float startZ;//始点のz座標

    [Header("Lane")]
    public int startLane;//始点レーン
    public int startWidth;//始点のレーン数
    public int endLane;//終点レーン
    public int endWidth;//終点のレーン数
    public float bodyWidthRatio = 0.8f;//ノーツ幅に対する帯の幅の割合

    [Header("Curve")]
    public SlideCurve curve = SlideCurve.Linear;
    public int curveSegments = 16;//曲線の帯を何分割して描くか（多いほど滑らか）

    [Header("Section")]
    public bool isFirstSection = true;//始点をタップで判定するか（slideの最初のセクション）。分岐の接続点から始まる場合と、始点をなくした場合はfalse（始点の時刻に押し直しなしで判定を始める）
    public bool isLastSection = true;//slideの最後のセクションか
    private bool showEndNote = true;//終点ノーツを表示するか（分岐の終点が親の中間ノーツにつながる場合、なくした終点、判定なしの中間はfalse）
    public bool EndIsJudged => showEndNote;//終点（中間）を取ったときに音を鳴らすか。表示しない終点（なくした終点を含む）には判定も音もない

    [HideInInspector] public List<float> checkpointTimes = new List<float>();//slide中の判定点の時刻
    [HideInInspector] public int nextCheckpoint = 0;//次に判定する判定点の番号
    [HideInInspector] public float lastHeldTime = float.NegativeInfinity;//最後に押されていた時刻（判定点の猶予用）
    [HideInInspector] public GameObject holdEffect;//押している間のエフェクト

    [Header("Children Objects")]
    public Transform StartNote;
    public Transform EndNote;
    public Transform HoldNote;

    private Mesh bodyMesh;//斜めの帯を描画するための動的メッシュ
    private Vector3[] bodyVertices;//帯の頂点（始点側から順に1行BodyColumns個ずつ）
    //帯の1行の頂点数。両端と、傾斜の折れ目2つ（帯が折れ目にかからない行では端に重ねる）
    private const int BodyColumns = LaneLayout.SegmentCount + 1;
    private readonly float[] columnLanes = new float[BodyColumns];//1行分の頂点のレーン位置（毎フレーム使い回す）

    private LaneSurfaceShape startShape;//始点・終点ノーツを傾斜に沿わせて描画する
    private LaneSurfaceShape endShape;
    private float frontOffset;//始点ノーツの中心から手前の面までの距離（手前の面が判定ラインに触れたときが判定のタイミング）
    private float endFrontOffset;//終点（中間）ノーツの同じ距離。中間ノーツは細いので始点とは違う

    void Awake()
    {
        if (StartNote != null) startShape = StartNote.gameObject.AddComponent<LaneSurfaceShape>();
        if (EndNote != null) endShape = EndNote.gameObject.AddComponent<LaneSurfaceShape>();

        if (HoldNote != null)
        {
            //HoldNoteのCubeメッシュを差し替え、頂点座標をそのまま使えるようにTransformを初期化
            bodyMesh = new Mesh();
            bodyMesh.MarkDynamic();//毎フレーム頂点を書き換えるメッシュとして扱わせる
            HoldNote.GetComponent<MeshFilter>().mesh = bodyMesh;
            HoldNote.localPosition = Vector3.zero;
            HoldNote.localRotation = Quaternion.identity;
            HoldNote.localScale = Vector3.one;
            //帯は半透明で、描く順番(renderQueue)が判定ラインより早く上から重ねられてしまう
            //Order in LayerはrenderQueueより優先されるので、0より大きくして判定ラインより後に描く
            HoldNote.GetComponent<Renderer>().sortingOrder = 1;
        }
    }

    public void Init(float startBar, float endBar, float startExpectedTime, float endExpectedTime,
                     int startLane, int startWidth, int endLane, int endWidth,
                     bool isFirstSection, bool isLastSection, bool showEndNote, List<float> checkpointTimes, SlideCurve curve)
    {
        this.curve = curve;
        this.checkpointTimes = checkpointTimes;
        this.nextCheckpoint = 0;
        this.startBar = startBar;
        this.endBar = endBar;
        this.endExpectedTime = endExpectedTime;
        this.startExpectedTime = startExpectedTime;
        this.startLane = startLane;
        this.startWidth = startWidth;
        this.endLane = endLane;
        this.endWidth = endWidth;
        this.isFirstSection = isFirstSection;
        this.isLastSection = isLastSection;
        this.showEndNote = showEndNote;

        //親は原点に置き、x位置は子オブジェクト側で決める
        transform.localPosition = Vector3.zero;

        //2つ目以降のセクションの始点は前のセクションの終点と重なるので表示しない
        if (!isFirstSection && StartNote != null) StartNote.gameObject.SetActive(false);
        //分岐の終点が親の中間ノーツにつながる場合は、親の中間ノーツが表示されるので表示しない
        if (!showEndNote && EndNote != null) EndNote.gameObject.SetActive(false);

        //角を丸める。始点と最後の終点には中心に線を入れ、中間ノーツ（最後以外のセクションの終点）は丸めるだけにする
        if (startShape != null) NoteManager.instance.ApplyNoteStyle(startShape, true);
        //中間ノーツは細いただの板にして、始点・終点と見分けやすくする
        if (endShape != null)
        {
            if (isLastSection) NoteManager.instance.ApplyNoteStyle(endShape, true);
            else NoteManager.instance.ApplyNoteStyle(endShape, false, NoteManager.instance.slideMidDepthRatio, true);
        }
        if (startShape != null) frontOffset = startShape.Depth / 2f;
        if (endShape != null) endFrontOffset = endShape.Depth / 2f;

        //直線なら1区間、曲線なら分割して帯を描く
        if (bodyMesh != null) SetupBodyMesh(curve == SlideCurve.Linear ? 1 : Mathf.Max(1, curveSegments));
    }

    //jsonの"curve"の文字列をSlideCurveに変換する
    public static SlideCurve ParseCurve(string curve)
    {
        switch (curve)
        {
            case "in_curve": return SlideCurve.In;
            case "out_curve": return SlideCurve.Out;
            default: return SlideCurve.Linear;
        }
    }

    //進み具合t(0〜1)を、曲線の種類に応じた移動の割合(0〜1)に変換する
    //譜面エディタの描画・判定も同じ式に合わせている
    private float Ease(float t)
    {
        switch (curve)
        {
            case SlideCurve.In: return 1f - (1f - t) * (1f - t);//最初に速く動く
            case SlideCurve.Out: return t * t;//最後に速く動く
            default: return t;
        }
    }

    //進み具合t(0〜1)におけるレーン範囲
    private void GetLaneRangeAtProgress(float t, out float lane, out float width)
    {
        float e = Ease(t);
        lane = Mathf.Lerp(startLane, endLane, e);
        width = Mathf.Lerp(startWidth, endWidth, e);
    }

    //時刻timeにおける判定ライン上のレーン範囲（lane, width）。小数になりうる
    public void GetLaneRangeAt(float time, out float lane, out float width)
    {
        //時刻をセクション内の進み具合(0〜1)に直す
        float t = Mathf.InverseLerp(startExpectedTime, endExpectedTime, time);
        GetLaneRangeAtProgress(t, out lane, out width);
    }

    //時刻timeにおける判定ライン上の中心レーン位置（エフェクト位置などで使用）
    public float GetCenterLaneAt(float time)
    {
        GetLaneRangeAt(time, out float lane, out float width);
        return lane + width / 2f;
    }

    //現在の小節位置に合わせて始点・終点・帯を動かす。押している間は帯の始点を判定ラインで止める（NoteManagerが毎フレーム呼ぶ）
    public void UpdatePosition(float presentBar)
    {
        this.presentBar = presentBar;

        startZ = (presentBar - startBar) * scrollSpeed;
        endZ = (presentBar - endBar) * scrollSpeed;

        transform.localPosition = Vector3.zero;

        //壁の位置の小節位置。これより奥の部分は表示しない
        float farBar = presentBar + LaneLayout.VisibleLength / scrollSpeed;
        //始点まで奥端より遠いうちは、まるごと表示しない
        bool visible = startBar <= farBar;
        if (gameObject.activeSelf != visible) gameObject.SetActive(visible);
        if (!visible) return;

        float t0 = 0f;//帯を描き始める進み具合
        float t1 = Mathf.Min(1f, Mathf.InverseLerp(startBar, endBar, farBar));//帯を描き終える進み具合（奥端で切る）

        if(state == LongNoteState.Holding)
        {
            //判定ライン上の位置まで始点を進める
            t0 = Mathf.InverseLerp(startBar, endBar, presentBar);
            startZ = 0;
            if(StartNote != null) StartNote.gameObject.SetActive(false);//押している間は始点ノーツを隠す
        }

        //帯の始点（押している間は判定ライン上）のレーン範囲
        GetLaneRangeAtProgress(t0, out float startLaneF, out float startWidthF);

        //x,yと傾きはLaneSurfaceShapeが決めるので、ここではz位置だけを設定する
        //高さは判定ラインより上（LaneLayout.NoteHeight）
        //押している間は始点を消しているので更新しない（判定ライン上の小数のレーン位置で毎フレーム板を作り直さないように）
        if(StartNote != null && StartNote.gameObject.activeSelf)
        {
            StartNote.localPosition = new Vector3(0, 0, startZ - frontOffset);
            startShape.SetRange(startLaneF, startWidthF, LaneLayout.NoteHeight);
        }
        if(EndNote != null)
        {
            bool showEnd = showEndNote && endBar <= farBar;
            if (EndNote.gameObject.activeSelf != showEnd) EndNote.gameObject.SetActive(showEnd);
            if (showEnd)
            {
                EndNote.localPosition = new Vector3(0, 0, endZ - endFrontOffset);
                endShape.SetRange(endLane, endWidth, LaneLayout.NoteHeight);
            }
        }
        if(bodyMesh != null)
        {
            UpdateBodyMesh(t0, t1);
        }

        //押している間のエフェクトを判定ライン上の現在位置に追従させる
        if(holdEffect != null)
        {
            EffectManager.instance.FollowLane(holdEffect, startLaneF + startWidthF / 2f);
        }
    }

    //帯をsegments個の行に分割したメッシュを用意する（頂点数と三角形は以後変わらない）
    //1行は傾斜の折れ目で区切ったBodyColumns個の頂点で、折れ目をまたぐ帯も面に沿って折れ曲がる
    //  0 ─ 1 ─ 2 ─ 3   ← 始点側
    //  4 ─ 5 ─ 6 ─ 7
    //  8 ─ 9 ─10 ─11   ← 終点側（segments=2の場合）
    private void SetupBodyMesh(int segments)
    {
        int vertexCount = (segments + 1) * BodyColumns;
        bodyVertices = new Vector3[vertexCount];
        var uv = new Vector2[vertexCount];
        var triangles = new int[segments * (BodyColumns - 1) * 6];

        for (int i = 0; i <= segments; i++)
        {
            float v = (float)i / segments;
            for (int c = 0; c < BodyColumns; c++)
            {
                uv[i * BodyColumns + c] = new Vector2((float)c / (BodyColumns - 1), v);
            }
        }
        int n = 0;
        for (int i = 0; i < segments; i++)
        {
            for (int c = 0; c < BodyColumns - 1; c++)
            {
                int a = i * BodyColumns + c;//この四角形の始点側の左
                int b = a + BodyColumns;//この四角形の終点側の左
                //上から見て時計回り（表面が上向き）
                triangles[n++] = a;
                triangles[n++] = a + 1;
                triangles[n++] = b;
                triangles[n++] = a + 1;
                triangles[n++] = b + 1;
                triangles[n++] = b;
            }
        }

        bodyMesh.Clear();
        bodyMesh.vertices = bodyVertices;
        bodyMesh.uv = uv;
        bodyMesh.triangles = triangles;
    }

    //進み具合t0からt1までの帯を、曲線に沿って頂点を並べて描く
    private void UpdateBodyMesh(float t0, float t1)
    {
        const float y = LaneLayout.NoteHeight;
        int segments = bodyVertices.Length / BodyColumns - 1;

        for (int i = 0; i <= segments; i++)
        {
            float t = Mathf.Lerp(t0, t1, (float)i / segments);
            //zは時間に比例（一定速度でスクロール）、レーン位置は曲線に沿って変化する
            float z = Mathf.Min((presentBar - Mathf.Lerp(startBar, endBar, t)) * scrollSpeed, startZ);
            GetLaneRangeAtProgress(t, out float lane, out float width);
            float center = lane + width / 2f;
            float half = width * bodyWidthRatio / 2f;
            float from = center - half;
            float to = center + half;

            //laneが大きいほどxは小さいので、x の小さい側（laneの大きい側）から並べる
            //折れ目が帯の外にある行では、Clampで端に重なり面積0の四角形になる
            columnLanes[0] = to;
            columnLanes[1] = Mathf.Clamp(LaneLayout.RightFold, from, to);
            columnLanes[2] = Mathf.Clamp(LaneLayout.LeftFold, from, to);
            columnLanes[3] = from;
            for (int c = 0; c < BodyColumns; c++)
            {
                bodyVertices[i * BodyColumns + c] = LaneLayout.SurfacePoint(columnLanes[c], y, z);
            }
        }

        bodyMesh.vertices = bodyVertices;
        bodyMesh.RecalculateNormals();//傾斜の上では法線も傾くので毎回計算し直す
        bodyMesh.RecalculateBounds();
    }

    //始点の判定が終わり、判定点の判定を始める（始点を逃した場合も呼ぶ）
    public void Activate()
    {
        state = LongNoteState.Holding;
    }

    //このセクションの判定を終える。エフェクトを消し、NoteManagerのリストから外してオブジェクトを消す
    public void Finish()
    {
        state = LongNoteState.Finished;
        if (holdEffect != null) Destroy(holdEffect);
        NoteManager.instance.RemoveLongNote(this);
        Destroy(gameObject);
    }

    //コードで作ったメッシュはオブジェクトを消しても残るので、一緒に消す
    void OnDestroy()
    {
        if (bodyMesh != null) Destroy(bodyMesh);
    }
}
