// 譜面エディタのプレビューへ知らせる（PreviewBridge.Send から呼ぶ）。エディタは window.kyurithmPreview.onEvent で受け取る
mergeInto(LibraryManager.library, {
  KyurithmPreviewEvent: function (typePtr, jsonPtr) {
    var type = UTF8ToString(typePtr);
    var json = UTF8ToString(jsonPtr);
    var target = window.kyurithmPreview;
    if (target && typeof target.onEvent === 'function') target.onEvent(type, json);
  }
});
