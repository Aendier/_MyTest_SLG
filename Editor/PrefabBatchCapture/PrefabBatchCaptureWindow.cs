using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

namespace UIR.EditorTools.PrefabCapture
{
    internal sealed class PrefabBatchCaptureWindow : EditorWindow
    {
        [SerializeField] private CaptureSettings settings = new CaptureSettings();
        [SerializeField] private ExistingOutputMode outputMode;
        [SerializeField] private Canvas targetCanvas;
        private Vector2 scroll;
        private bool showProblems = true;
        [SerializeField] private bool showSourceFolders = true;
        private ReorderableList sourceFolderList;
        private Func<Task<byte[]>> queuedCapture;
        private TaskCompletionSource<byte[]> queuedCompletion;
        private CancellationTokenRegistration queuedCancellation;
        private string PrefKey { get { return "UIR.PrefabBatchCapture.Settings." + Application.dataPath; } }

        [MenuItem("UIR/Prefab 批量截图")]
        public static void Open()
        {
            var window = GetWindow<PrefabBatchCaptureWindow>("Prefab 批量截图");
            window.minSize = new Vector2(530, 600);
        }

        private void OnEnable()
        {
            string json = EditorPrefs.GetString(PrefKey, "");
            if (!string.IsNullOrEmpty(json))
            {
                try
                {
                    // 用初始化后的对象接收旧配置，保证新增字段拥有有效默认值。
                    settings = new CaptureSettings();
                    JsonUtility.FromJsonOverwrite(json, settings);
                    if (!json.Contains("\"sourceFolders\"")) settings.sourceFolders = null;
                    if (!json.Contains("\"uiReferenceResolution\""))
                    { settings.width = 750; settings.height = 1334; }
                }
                catch { settings = new CaptureSettings(); }
            }
            // 仅保留 UI 工具公开的选项，避免旧配置中已移除的透明、缩放和高级参数继续影响截图。
            settings = new CaptureSettings
            {
                sourceFolder = settings.sourceFolder, workbookPath = settings.workbookPath,
                sourceFolders = new List<string>(settings.GetSourceFolders()),
                pngFolderName = settings.pngFolderName, openExcelWhenFinished = settings.openExcelWhenFinished,
                targetCanvasId = settings.targetCanvasId, targetCanvas = settings.targetCanvas,
                width = settings.width, height = settings.height,
                background = settings.background, flipVertically = settings.flipVertically
            };
            if (string.IsNullOrEmpty(settings.workbookPath))
                settings.workbookPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Prefab截图.xlsx");
            settings.ResolveTargetCanvas();
            if (settings.targetCanvas == null && targetCanvas != null) settings.SetTargetCanvas(targetCanvas);
            targetCanvas = settings.targetCanvas;
            InitializeSourceFolderList();
            PrefabCaptureJob.Changed += Repaint;
            PrefabCaptureJob.WorkbookCompleted += OnWorkbookCompleted;
        }

        private void OnDisable()
        {
            PrefabCaptureJob.Changed -= Repaint;
            PrefabCaptureJob.WorkbookCompleted -= OnWorkbookCompleted;
            EditorPrefs.SetString(PrefKey, JsonUtility.ToJson(settings));
            PrefabCaptureJob.Cancel();
        }

        private void OnGUI()
        {
            if (Event.current.type == EventType.Repaint && queuedCapture != null) ExecuteQueuedCapture();
            scroll = EditorGUILayout.BeginScrollView(scroll);
            EditorGUILayout.LabelField("UI Prefab 静态批量截图", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox("递归处理界面预制体，不进入 Play Mode。按 Game 画面分辨率完成 UI 布局并截取整幅画面。加载/渲染按帧执行，GPU 回读和文件导出异步完成。请保持本窗口可见，以接收重绘。", MessageType.Info);
            using (new EditorGUI.DisabledScope(PrefabCaptureJob.Busy))
            {
                string previousSettings = PrefabCaptureJob.CaptureConfigurationJson(settings);
                EditorGUI.BeginChangeCheck();
                DrawSource();
                DrawOutput();
                EditorGUILayout.Space();
                // 将同一组画面参数放在一起，宽高并排便于调整截图比例。
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    EditorGUILayout.LabelField("截图设置", EditorStyles.boldLabel);
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        settings.width = EditorGUILayout.IntField("截图宽度（像素）", settings.width);
                        settings.height = EditorGUILayout.IntField("截图高度（像素）", settings.height);
                    }
                    if (GUILayout.Button("恢复项目 UI 设计尺寸（750×1334）"))
                    {
                        settings.width = 750; settings.height = 1334;
                        GUI.changed = true;
                    }
                    EditorGUILayout.HelpBox("截图宽高决定完整 Game 画面的比例和 PNG 尺寸，默认 750×1334。指定 Canvas 后沿用其布局与缩放，并包含该根 Canvas 下已有的界面；留空则自动创建临时 Canvas。", MessageType.None);
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        // 固定颜色框宽度，避免随窗口拉长；翻转开关紧邻显示。
                        EditorGUILayout.LabelField("背景色", GUILayout.Width(48));
                        settings.background = EditorGUILayout.ColorField(GUIContent.none, settings.background, true, false, false, GUILayout.Width(110));
                        GUILayout.Space(16);
                        settings.flipVertically = EditorGUILayout.ToggleLeft(new GUIContent("垂直翻转", "默认适用于本工程 D3D GameView；如成图上下颠倒，取消勾选并重新预检。"), settings.flipVertically, GUILayout.Width(100));
                        GUILayout.FlexibleSpace();
                    }
                }
                if (EditorGUI.EndChangeCheck())
                {
                    if (previousSettings != PrefabCaptureJob.CaptureConfigurationJson(settings)) PrefabCaptureJob.Invalidate();
                    EditorPrefs.SetString(PrefKey, JsonUtility.ToJson(settings));
                }
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("保存当前配置", GUILayout.Height(28))) EditorPrefs.SetString(PrefKey, JsonUtility.ToJson(settings));
                    if (GUILayout.Button("预检", GUILayout.Height(28))) PrefabCaptureJob.Preflight(settings);
                }
            }
            DrawResults();
            EditorGUILayout.EndScrollView();
        }

        internal static Task<byte[]> CaptureOnRepaint(Func<Task<byte[]>> capture, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var window = GetWindow<PrefabBatchCaptureWindow>(false, "Prefab 批量截图", false);
            var completion = new TaskCompletionSource<byte[]>();
            window.queuedCapture = capture;
            window.queuedCompletion = completion;
            window.queuedCancellation = token.Register(() =>
            {
                window.queuedCapture = null; window.queuedCompletion = null;
                completion.TrySetCanceled();
            });
            // GameView 原生合成依赖真实 GUI Repaint 上下文，不能从 update 直接调用其底层渲染函数。
            window.Repaint();
            return completion.Task;
        }

        private async void ExecuteQueuedCapture()
        {
            Func<Task<byte[]>> capture = queuedCapture;
            TaskCompletionSource<byte[]> completion = queuedCompletion;
            queuedCapture = null; queuedCompletion = null;
            queuedCancellation.Dispose();
            try { completion.TrySetResult(await capture()); }
            catch (Exception error) { completion.TrySetException(error); }
        }

        private void InitializeSourceFolderList()
        {
            sourceFolderList = new ReorderableList(settings.sourceFolders, typeof(string), true, false, true, true);
            sourceFolderList.headerHeight = 0;
            sourceFolderList.elementHeight = EditorGUIUtility.singleLineHeight + 6;
            sourceFolderList.drawElementCallback = (rect, index, active, focused) =>
            {
                rect.y += 2;
                rect.height = EditorGUIUtility.singleLineHeight;
                string path = settings.sourceFolders[index];
                var current = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<DefaultAsset>(path);
                EditorGUI.LabelField(new Rect(rect.x, rect.y, 26, rect.height), (index + 1).ToString());
                rect.xMin += 26;
                var selected = EditorGUI.ObjectField(rect, new GUIContent("", path), current, typeof(DefaultAsset), false);
                if (selected != current)
                {
                    string selectedPath = selected == null ? "" : AssetDatabase.GetAssetPath(selected);
                    if (selected == null || IsSourceFolder(selectedPath)) settings.sourceFolders[index] = selectedPath;
                }
            };
            sourceFolderList.onAddCallback = list => { settings.sourceFolders.Add(""); GUI.changed = true; };
            sourceFolderList.onRemoveCallback = list => { ReorderableList.defaultBehaviours.DoRemoveButton(list); GUI.changed = true; };
            sourceFolderList.onReorderCallback = list => GUI.changed = true;
        }

        private static bool IsSourceFolder(string path)
        {
            return (path == "Assets" || path.StartsWith("Assets/", StringComparison.Ordinal)) && AssetDatabase.IsValidFolder(path);
        }

        private void HandleSourceFolderDrop(Rect area, bool allowSingle)
        {
            Event current = Event.current;
            if (!GUI.enabled || !area.Contains(current.mousePosition)
                || (current.type != EventType.DragUpdated && current.type != EventType.DragPerform)
                || (!allowSingle && DragAndDrop.objectReferences.Length < 2)) return;
            var folders = new List<string>();
            foreach (var asset in DragAndDrop.objectReferences)
            {
                string path = AssetDatabase.GetAssetPath(asset);
                if (IsSourceFolder(path) && !folders.Contains(path)) folders.Add(path);
            }
            if (folders.Count == 0) return;
            DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
            if (current.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                foreach (string path in folders)
                    if (!settings.sourceFolders.Contains(path)) settings.sourceFolders.Add(path);
                GUI.changed = true;
            }
            current.Use();
        }

        private void DrawSource()
        {
            showSourceFolders = EditorGUILayout.Foldout(showSourceFolders, "扫描文件夹（" + settings.sourceFolders.Count + "）", true);
            HandleSourceFolderDrop(GUILayoutUtility.GetLastRect(), true);
            if (showSourceFolders)
            {
                Rect area = GUILayoutUtility.GetRect(0, sourceFolderList.GetHeight(), GUILayout.ExpandWidth(true));
                // 多选拖入时先接收整个列表的事件，避免 ObjectField 只取第一个文件夹。
                HandleSourceFolderDrop(area, settings.sourceFolders.Count == 0);
                sourceFolderList.DoList(area);
            }
            var selectedCanvas = (Canvas)EditorGUILayout.ObjectField(new GUIContent("指定 Canvas（可选）", "拖入已打开场景中的 Canvas；临时实例直接生成在它下面。"), settings.targetCanvas, typeof(Canvas), true);
            if (selectedCanvas != settings.targetCanvas)
            {
                targetCanvas = selectedCanvas;
                settings.SetTargetCanvas(selectedCanvas);
            }
            if (settings.targetCanvas == null && !string.IsNullOrEmpty(settings.targetCanvasId))
            {
                EditorGUILayout.HelpBox("原 Canvas 不可用。请打开对应场景并重新指定，或清除指定后使用临时 Canvas。", MessageType.Warning);
                if (GUILayout.Button("清除 Canvas 指定")) { targetCanvas = null; settings.SetTargetCanvas(null); GUI.changed = true; }
            }
        }

        private void DrawOutput()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                settings.workbookPath = EditorGUILayout.TextField("XLSX 完整路径", settings.workbookPath);
                if (GUILayout.Button("选择…", GUILayout.Width(65))) PickOutput();
            }
            // 默认名称仅用于显示，未手动修改时继续跟随表格文件名，并保留既有续作配置。
            EditorGUI.BeginChangeCheck();
            string pngFolderName = EditorGUILayout.TextField(new GUIContent("PNG 文件夹名", "默认与表格文件同名，位于 XLSX 同目录；可直接修改。"),
                string.IsNullOrWhiteSpace(settings.pngFolderName) ? PrefabCaptureJob.GetPngFolderName(settings) : settings.pngFolderName);
            if (EditorGUI.EndChangeCheck()) settings.pngFolderName = pngFolderName;
            settings.openExcelWhenFinished = EditorGUILayout.Toggle(new GUIContent("完成后打开 Excel", "整批处理结束且 XLSX 写入成功后，用系统默认表格程序打开；取消或导出失败时不打开。"), settings.openExcelWhenFinished);
        }

        private void OnWorkbookCompleted(string workbookPath)
        {
            if (!settings.openExcelWhenFinished) return;
            // 由窗口在主线程处理系统打开操作；后台导出只负责生成文件。
            try { EditorUtility.OpenWithDefaultApp(workbookPath); }
            catch (Exception error) { Debug.LogWarning("表格已生成，但自动打开失败：" + error.Message + "\n" + workbookPath); }
        }

        private void PickOutput()
        {
            string directory;
            try { directory = Path.GetDirectoryName(settings.workbookPath); }
            catch { directory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory); }
            string result = EditorUtility.SaveFilePanel("选择表格生成路径", directory, "Prefab截图", "xlsx");
            if (!string.IsNullOrEmpty(result)) { settings.workbookPath = result; PrefabCaptureJob.Invalidate(); }
        }

        private void DrawResults()
        {
            EditorGUILayout.Space();
            EditorGUILayout.HelpBox(PrefabCaptureJob.Message, MessageType.Info);
            if (!string.IsNullOrEmpty(PrefabCaptureJob.Error)) EditorGUILayout.HelpBox(PrefabCaptureJob.Error, MessageType.Error);
            if (!string.IsNullOrEmpty(PrefabCaptureJob.PreflightCacheWarning)) EditorGUILayout.HelpBox(PrefabCaptureJob.PreflightCacheWarning, MessageType.Warning);
            if (PrefabCaptureJob.Total > 0)
            {
                Rect rect = GUILayoutUtility.GetRect(0, 20, GUILayout.ExpandWidth(true));
                EditorGUI.ProgressBar(rect, (float)PrefabCaptureJob.Completed / PrefabCaptureJob.Total,
                    PrefabCaptureJob.Completed + " / " + PrefabCaptureJob.Total);
            }
            if (PrefabCaptureJob.Busy)
            {
                EditorGUILayout.LabelField("预估剩余", FormatSeconds(PrefabCaptureJob.RemainingSeconds));
                using (new EditorGUI.DisabledScope(PrefabCaptureJob.Cancelling))
                    if (GUILayout.Button("取消（保留已完成结果）", GUILayout.Height(30))) PrefabCaptureJob.Cancel();
                return;
            }
            if (PrefabCaptureJob.Items.Count == 0) return;
            EditorGUILayout.LabelField("预检统计", "总数 " + PrefabCaptureJob.Items.Count + " / 有效 " + PrefabCaptureJob.ValidCount
                + " / 问题 " + (PrefabCaptureJob.Items.Count - PrefabCaptureJob.ValidCount));
            EditorGUILayout.LabelField("本次预检", "新检查 " + PrefabCaptureJob.PreflightCheckedCount + " / 复用 " + PrefabCaptureJob.PreflightReusedCount);
            EditorGUILayout.LabelField("批次预计耗时", FormatSeconds(PrefabCaptureJob.EstimatedSeconds));
            EditorGUILayout.LabelField("预计输出总大小", EditorUtility.FormatBytes(PrefabCaptureJob.EstimatedBytes) + "（PNG + XLSX，粗估）");
            EditorGUILayout.SelectableLabel("PNG：" + PrefabCaptureJob.PngDirectory, GUILayout.Height(30));
            if (PrefabCaptureJob.ExistingOutput)
                EditorGUILayout.HelpBox("输出位置已有结果。默认续作；配置和依赖一致的成功项可复用。覆盖只替换本批次同名文件，不清空目录。", MessageType.Warning);
            if (!string.IsNullOrEmpty(PrefabCaptureJob.PriorRecordError)) EditorGUILayout.HelpBox(PrefabCaptureJob.PriorRecordError, MessageType.Warning);
            outputMode = (ExistingOutputMode)GUILayout.Toolbar((int)outputMode, new[] { "续作 / 新建", "覆盖", "另存" });
            using (new EditorGUI.DisabledScope(!PrefabCaptureJob.Ready))
            {
                if (GUILayout.Button(outputMode == ExistingOutputMode.SaveAs ? "选择另存路径并重新预检" : "开始截图", GUILayout.Height(32)))
                {
                    if (outputMode == ExistingOutputMode.SaveAs) { PickOutput(); outputMode = ExistingOutputMode.Resume; }
                    else if (outputMode != ExistingOutputMode.Overwrite || EditorUtility.DisplayDialog("确认覆盖", "将替换此表格、续作记录及本批次同名 PNG：\n"
                        + settings.workbookPath + "\n\n" + PrefabCaptureJob.PngDirectory + "\n目录内其他文件会保留。", "覆盖并开始", "返回"))
                        PrefabCaptureJob.Run(settings, outputMode);
                }
            }
            showProblems = EditorGUILayout.Foldout(showProblems, "问题列表", true);
            if (showProblems)
            {
                // 可视列表限制绘制数量，避免大量问题项反过来拖慢编辑器；完整结果写入表格。
                int shown = 0;
                foreach (var item in PrefabCaptureJob.Items)
                {
                    if (string.IsNullOrEmpty(item.Problem)) continue;
                    if (++shown > 100) { EditorGUILayout.LabelField("仅显示前 100 项，其余见导出结果。"); break; }
                    EditorGUILayout.HelpBox(item.Row.AssetPath + "\n" + item.Problem, MessageType.Error);
                }
            }
        }

        private static string FormatSeconds(double seconds)
        { return seconds <= 0 ? "计算中…" : TimeSpan.FromSeconds(seconds).ToString(@"hh\:mm\:ss"); }
    }
}
