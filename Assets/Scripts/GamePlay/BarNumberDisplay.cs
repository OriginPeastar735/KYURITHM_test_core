using System.Collections.Generic;
using TMPro;
using UnityEngine;

//プレビューで、小節線の両端（斜面の外側）に小節番号を出す。番号は小節線と一緒に流れてくる
//判定ラインに着いた番号は「今の小節」として、次の小節線が来るまで判定ラインの横に大きく残す
//シーンには置かず、GameManagerが作る（フォントはコンボ表示と同じものを使う）。位置はNoteManagerが毎フレーム渡す
public class BarNumberDisplay : MonoBehaviour
{
    const int PoolSize = 32;//一度に出せる番号の数
    const float FontSize = 2.6f;//判定ラインの所での文字の大きさ（TextMeshProは10で1単位）
    const float CurrentScale = 1.3f;//今の小節の文字の大きさ（流れてくる番号に対する倍率）
    const float DistanceKeep = 0.5f;//奥でも読めるよう、遠近で小さくなる分をどれだけ打ち消すか（0で遠近どおり、1で同じ大きさ）
    const float SideMargin = 0.1f;//斜面の端から文字までの隙間（画面の端との隙間も同じ）
    const float Lift = 0.1f;//レールと重ならないよう上げる高さ
    static readonly Color ComingColor = new Color(0.75f, 0.8f, 0.88f);//流れてくる番号
    static readonly Color CurrentColor = Color.white;//今の小節

    //番号1つ分（左右の文字）
    class Item
    {
        public int number;
        public float width;//文字の幅（大きさ1のとき）
        public bool used;//このフレームで出すか
        public TextMeshPro left, right;
    }

    private readonly Item[] pool = new Item[PoolSize];//番号 % PoolSize の場所を使う（続き番号なので重ならず、同じ番号の文字は作り直さない）
    private TMP_FontAsset font;
    private Camera cam;

    public static BarNumberDisplay Create(TMP_FontAsset font)
    {
        BarNumberDisplay display = new GameObject("BarNumberDisplay").AddComponent<BarNumberDisplay>();
        display.font = font;
        return display;
    }

    //current: 今の小節の番号（0なら出さない）
    //coming: これから来る小節線の番号とz位置（近い順、番号は続いている）
    public void Show(int current, List<(int number, float z)> coming)
    {
        if (cam == null) cam = Camera.main;
        if (cam == null) return;
        foreach (Item item in pool)
        {
            if (item != null) item.used = false;
        }

        //次の番号が近づいてきたら、重ならないよう今の番号を薄くして入れ替わる
        if (current > 0) Place(current, 0f, true, coming.Count > 0 ? GapAlpha(0f, coming[0].z, CurrentScale) : 1f);

        int count = Mathf.Min(coming.Count, PoolSize - 1);
        for (int i = 0; i < count; i++)
        {
            //奥で1つ手前の番号と重なるものは出さず、間が空いてきたら少しずつ出す
            float alpha = i == 0 ? 1f : GapAlpha(coming[i - 1].z, coming[i].z, 1f);
            if (alpha > 0f) Place(coming[i].number, coming[i].z, false, alpha);
        }

        foreach (Item item in pool)
        {
            if (item == null || item.used == item.left.gameObject.activeSelf) continue;
            item.left.gameObject.SetActive(item.used);
            item.right.gameObject.SetActive(item.used);
        }
    }

    //カメラからの距離が、判定ラインまでの距離の何倍か（奥は-z側）
    float DistanceRatio(float z) => (cam.transform.position.z - z) / cam.transform.position.z;

    //2つの番号の画面上での縦の間隔から決める濃さ。文字の高さより狭ければ0
    float GapAlpha(float nearZ, float farZ, float nearScale)
    {
        float drop = Mathf.Abs(cam.transform.position.y - LaneLayout.SurfacePos(0f).y);//消失点から斜面の端までの高さ
        float nearRatio = DistanceRatio(nearZ);
        float gap = drop * (1f / nearRatio - 1f / DistanceRatio(farZ));
        float textHeight = FontSize * 0.1f * nearScale * Mathf.Pow(nearRatio, DistanceKeep - 1f);
        return Mathf.Clamp01((gap / textHeight - 0.8f) / 0.3f);
    }

    void Place(int number, float z, bool isCurrent, float alpha)
    {
        Item item = pool[number % PoolSize] ??= CreateItem();
        if (item.number != number)
        {
            item.number = number;
            item.left.text = item.right.text = number.ToString();
            item.width = item.left.GetPreferredValues(item.left.text).x;
        }
        item.used = true;

        float scale = Mathf.Pow(DistanceRatio(z), DistanceKeep);
        float textScale = isCurrent ? scale * CurrentScale : scale;
        //判定ラインの近くは画面の端まで狭いので、桁が多いときは入る大きさまで縮める
        float screenEdge = cam.ViewportToWorldPoint(new Vector3(0f, 0.5f, cam.transform.position.z - z)).x;//lane0側（画面の左端）
        float room = screenEdge - LaneLayout.SurfacePos(0f).x - SideMargin * 2f * scale;
        if (room > 0f) textScale = Mathf.Min(textScale, room / item.width);
        Color color = isCurrent ? CurrentColor : ComingColor;
        color.a = alpha;
        PlaceText(item.left, 0f, 1f, z, scale, textScale, color);
        PlaceText(item.right, InputManager.LaneCount, -1f, z, scale, textScale, color);
    }

    //side: 外側の向き（lane0側は+x、反対側は-x）
    void PlaceText(TextMeshPro text, float lane, float side, float z, float scale, float textScale, Color color)
    {
        Vector3 position = LaneLayout.SurfacePos(lane);
        position.x += side * SideMargin * scale;
        position.y += Lift * scale;
        position.z = z;
        text.transform.SetPositionAndRotation(position, cam.transform.rotation);
        text.transform.localScale = Vector3.one * textScale;
        text.color = color;
    }

    Item CreateItem()
    {
        //カメラは-z方向を向くので、lane0側（+x）が画面の左
        return new Item
        {
            left = CreateText("BarNumberLeft", TextAlignmentOptions.Right, 1f),
            right = CreateText("BarNumberRight", TextAlignmentOptions.Left, 0f)
        };
    }

    //pivotX: レーン側の端を基準にして、桁が増えたら外側へ伸ばす
    TextMeshPro CreateText(string name, TextAlignmentOptions alignment, float pivotX)
    {
        GameObject obj = new GameObject(name);
        obj.transform.SetParent(transform, false);
        TextMeshPro text = obj.AddComponent<TextMeshPro>();
        if (font != null) text.font = font;
        text.fontSize = FontSize;
        text.alignment = alignment;
        text.textWrappingMode = TextWrappingModes.NoWrap;
        text.rectTransform.pivot = new Vector2(pivotX, 0.5f);
        text.rectTransform.sizeDelta = new Vector2(1f, 0.5f);
        obj.SetActive(false);//Showで出す
        return text;
    }
}
