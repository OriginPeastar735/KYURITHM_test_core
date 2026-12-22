using UnityEngine;

//プレビューのオート: センサーやキーの代わりに、ノーツのちょうどの時刻に押したことにする（InputManagerが毎フレーム呼ぶ）
//判定は普段と同じJudgeManagerの処理を通るので、判定・音・エフェクトの見え方を本番と同じに確かめられる
public static class PreviewAutoPlay
{
    const float HoldLead = 0.03f;//holdは判定ラインに来る少し前から押しておく（判定のフレームで押されているように）
    const float SlideTail = 0.03f;//slideは終点を過ぎても少しだけ押し続ける（終点の判定を取りこぼさないように）

    public static void Fill(InputManager input)
    {
        MusicManager music = MusicManager.instance;
        NoteManager notes = NoteManager.instance;
        if (music == null || notes == null) return;

        float judgeOffset = JudgeManager.JudgeOffset;
        float now = music.CurrentPlayTime - judgeOffset;//JudgeManagerがこのフレームの判定に使う時刻

        //tap: 判定ラインに来たら、ちょうどその時刻に押したことにする（同じレーンで重なったものは次のフレームで押す）
        foreach (Note note in notes.notes)
        {
            if (note == null) continue;
            if (note.expectedTime > now) break;//時刻順なので、ここから先はまだ来ていない
            input.AutoPress(note.lane, note.width, music.ToTimestamp(note.expectedTime + judgeOffset));
        }

        //hold: 判定ラインに来る少し前から押し続ける
        foreach (Hold hold in notes.holds)
        {
            if (hold == null) continue;
            if (hold.expectedTime - HoldLead > now) break;
            input.AutoHold(hold.lane, hold.width);
        }

        //slide: 始点はちょうどの時刻に押し、その後は判定ライン上の範囲を押し続ける
        foreach (LongNote ln in notes.LongNotes)
        {
            if (ln == null) continue;
            if (ln.startExpectedTime > now) break;
            if (ln.isFirstSection && ln.state == LongNoteState.None)
            {
                input.AutoPress(ln.startLane, ln.startWidth, music.ToTimestamp(ln.startExpectedTime + judgeOffset));
                continue;
            }
            if (now > ln.endExpectedTime + SlideTail) continue;
            ln.GetLaneRangeAt(now, out float lane, out float width);
            int from = Mathf.FloorToInt(lane);
            input.AutoHold(from, Mathf.Max(1, Mathf.CeilToInt(lane + width) - from));
        }
    }
}
