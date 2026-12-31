using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Newtonsoft.Json;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

//譜面エディタのプレビュー（ゲームのWebGL版）のためのメニュー
//  エディタで試す: 譜面JSONと楽曲を選んで、Playシーンをプレビューとして再生する（WebGLに書き出さずに確かめる）
//  書き出す: Playシーンだけを WebGL で書き出し、output_preview/preview.zip を作る（エディタのリポジトリの Release に上げる）
public static class PreviewTools
{
    const string PlayScenePath = "Assets/Scenes/Play.unity";
    const string OutputRoot = "output_preview";//ビルドの置き場（git に入れない output_* ）
    const string LastFolderKey = "KyurithmPreviewLastFolder";

    [MenuItem("KYURITHM/プレビュー/エディタで試す（オート）")]
    static void TestAuto() => TestInEditor("auto");

    [MenuItem("KYURITHM/プレビュー/エディタで試す（テストプレイ）")]
    static void TestPlay() => TestInEditor("play");

    static void TestInEditor(string mode)
    {
        if (EditorApplication.isPlaying)
        {
            EditorUtility.DisplayDialog("プレビュー", "再生を止めてから選んでください。", "OK");
            return;
        }
        string folder = EditorPrefs.GetString(LastFolderKey, Application.dataPath);
        string chartPath = EditorUtility.OpenFilePanel("譜面（エディタで出力したJSON）", folder, "json");
        if (string.IsNullOrEmpty(chartPath)) return;
        EditorPrefs.SetString(LastFolderKey, Path.GetDirectoryName(chartPath));
        //楽曲は選ばなくてもよい（曲なしで、時計だけ進める）
        string audioPath = EditorUtility.OpenFilePanel("楽曲（なしで試すならキャンセル）", Path.GetDirectoryName(chartPath), "mp3,wav,ogg,m4a,flac");

        ChartData chart;
        try
        {
            chart = JsonConvert.DeserializeObject<ChartData>(File.ReadAllText(chartPath));
        }
        catch (Exception e)
        {
            EditorUtility.DisplayDialog("プレビュー", "譜面を読めませんでした。\n" + e.Message, "OK");
            return;
        }

        //Webのエディタが送るのと同じ形の指示。設定はモードだけ（ほかはゲームの初期値。キーは A S D F J K L ;）
        var request = new PreviewRequest
        {
            chart = chart,
            audioUrl = string.IsNullOrEmpty(audioPath) ? null : audioPath,
            audioName = string.IsNullOrEmpty(audioPath) ? null : Path.GetFileName(audioPath),
            startTick = 0,
            leadInTicks = 1920 * 2,
            settings = new PreviewSettings { mode = mode },
        };
        SessionState.SetString(PreviewBridge.EditorTestKey, JsonConvert.SerializeObject(request));

        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        EditorSceneManager.OpenScene(PlayScenePath);
        EditorApplication.EnterPlaymode();
    }

    [MenuItem("KYURITHM/プレビュー/書き出す（WebGL）")]
    static void Export()
    {
        if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.WebGL, BuildTarget.WebGL))
        {
            EditorUtility.DisplayDialog("プレビュー", "WebGL のモジュールが入っていません。Unity Hub から、この版の Unity に「Web Build Support」を追加してください。", "OK");
            return;
        }
        if (!EditorUtility.DisplayDialog("プレビュー", "Playシーンを WebGL で書き出します。数分かかります。\n（ビルドの種類を一時的に WebGL に切り替え、終わったら元に戻します）", "書き出す", "やめる")) return;
        string zipPath = ExportZip();
        if (zipPath == null)
        {
            EditorUtility.DisplayDialog("プレビュー", "書き出しに失敗しました。Console のエラーを見てください。", "OK");
            return;
        }
        EditorUtility.DisplayDialog("プレビュー", $"書き出しました。\n{zipPath}\n\nエディタのリポジトリの Releases で新しいリリースを作り、この preview.zip を付けて公開してください。", "OK");
        EditorUtility.RevealInFinder(zipPath);
    }

    //コマンドから書き出す（確認の画面を出さない）
    //  Unity.exe -batchmode -quit -projectPath <この場所> -executeMethod PreviewTools.ExportFromCommandLine
    public static void ExportFromCommandLine()
    {
        string zipPath = ExportZip();
        if (zipPath == null) EditorApplication.Exit(1);//失敗をコマンドに知らせる
        Debug.Log("プレビューを書き出しました: " + zipPath);
    }

    //Playシーンを WebGL で書き出して zip にする。できた zip の場所を返す（失敗したら null）
    static string ExportZip()
    {
        BuildTarget previousTarget = EditorUserBuildSettings.activeBuildTarget;
        BuildTargetGroup previousGroup = BuildPipeline.GetBuildTargetGroup(previousTarget);
        WebGLCompressionFormat previousCompression = PlayerSettings.WebGL.compressionFormat;
        string root = Path.GetFullPath(OutputRoot);
        string buildDir = Path.Combine(root, "preview");
        string zipPath = Path.Combine(root, "preview.zip");
        try
        {
            //GitHub Pages は圧縮したファイルをそのまま配れないので、圧縮しないで書き出す
            PlayerSettings.WebGL.compressionFormat = WebGLCompressionFormat.Disabled;
            if (Directory.Exists(buildDir)) Directory.Delete(buildDir, true);

            BuildReport report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { PlayScenePath },
                locationPathName = buildDir,
                target = BuildTarget.WebGL,
                targetGroup = BuildTargetGroup.WebGL,
                options = BuildOptions.None,
            });
            if (report.summary.result != BuildResult.Succeeded) return null;

            //曲データ（StreamingAssets/Songs）は公開しない。プレビューの楽曲はエディタから受け取る
            string streaming = Path.Combine(buildDir, "StreamingAssets");
            if (Directory.Exists(streaming)) Directory.Delete(streaming, true);

            WriteManifest(buildDir);
            if (File.Exists(zipPath)) File.Delete(zipPath);
            CreateZip(buildDir, zipPath);
            return zipPath;
        }
        finally
        {
            //書き出しのためだけに変えた設定を戻して保存する（戻さないと ProjectSettings に残る）
            PlayerSettings.WebGL.compressionFormat = previousCompression;
            AssetDatabase.SaveAssets();
            if (EditorUserBuildSettings.activeBuildTarget != previousTarget)
            {
                EditorUserBuildSettings.SwitchActiveBuildTarget(previousGroup, previousTarget);
            }
        }
    }

    //フォルダの中身をzipの一番上に置く（公開の手順が preview/ に展開する）
    static void CreateZip(string sourceDir, string zipPath)
    {
        using (var zipStream = new FileStream(zipPath, FileMode.Create))
        using (var zip = new ZipArchive(zipStream, ZipArchiveMode.Create))
        {
            foreach (string file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
            {
                string entryName = file.Substring(sourceDir.Length).TrimStart('\\', '/').Replace('\\', '/');
                ZipArchiveEntry entry = zip.CreateEntry(entryName, System.IO.Compression.CompressionLevel.Optimal);
                using (Stream to = entry.Open())
                using (Stream from = File.OpenRead(file))
                {
                    from.CopyTo(to);
                }
            }
        }
    }

    //エディタが読む preview/manifest.json（エディタの js/preview.js の先頭の決まりと合わせる）
    static void WriteManifest(string buildDir)
    {
        string buildFiles = Path.Combine(buildDir, "Build");
        string Find(string suffix)
        {
            string file = Directory.GetFiles(buildFiles).FirstOrDefault(f => f.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
            if (file == null) throw new FileNotFoundException("書き出したファイルが見つかりません: *" + suffix);
            return "Build/" + Path.GetFileName(file);
        }

        long totalBytes = new[] { ".loader.js", ".data", ".framework.js", ".wasm" }
            .Sum(suffix => new FileInfo(Path.Combine(buildDir, Find(suffix))).Length);
        var manifest = new
        {
            //ゲームの版に書き出した日時を付ける（同じ版で書き出し直しても、エディタが「新しくなった」と分かるように）
            version = PlayerSettings.bundleVersion + "-" + DateTime.Now.ToString("yyyyMMddHHmm"),
            chartFormat = PreviewBridge.ChartFormat,
            playbackSpeed = true,//再生速度を変えられる（エディタは、これが無い古いゲームでは速さのボタンを押せなくする）
            totalBytes,
            loaderUrl = Find(".loader.js"),
            dataUrl = Find(".data"),
            frameworkUrl = Find(".framework.js"),
            codeUrl = Find(".wasm"),
        };
        File.WriteAllText(Path.Combine(buildDir, "manifest.json"), JsonConvert.SerializeObject(manifest, Formatting.Indented));
    }
}
