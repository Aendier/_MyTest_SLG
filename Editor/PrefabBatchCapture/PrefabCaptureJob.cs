using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.UI;
using Debug = UnityEngine.Debug;

namespace UIR.EditorTools.PrefabCapture
{
    [InitializeOnLoad]
    internal static class PrefabCaptureJob
    {
        public static bool Busy { get; private set; }
        public static bool Ready { get; private set; }
        public static bool Cancelling { get; private set; }
        public static string Message { get; private set; } = "选择目录和输出文件后，先执行预检。";
        public static string Error { get; private set; }
        public static int Completed { get; private set; }
        public static int Total { get; private set; }
        public static int ValidCount { get; private set; }
        public static int PreflightCheckedCount { get; private set; }
        public static int PreflightReusedCount { get; private set; }
        public static string PreflightCacheWarning { get; private set; }
        public static string PriorRecordError { get; private set; }
        public static double EstimatedSeconds { get; private set; }
        public static long EstimatedBytes { get; private set; }
        public static double RemainingSeconds { get; private set; }
        public static bool ExistingOutput { get; private set; }
        public static string PngDirectory { get; private set; }
        public static readonly List<PreflightItem> Items = new List<PreflightItem>();
        public static event Action Changed;
        public static event Action<string> WorkbookCompleted;

        private static CancellationTokenSource cancellation;
        private static CaptureSettings checkedSettings;
        private static string settingsJson;
        private static CaptureManifest previousManifest;
        private static bool lifecycleLocked;
        private static PrefabCaptureRenderer activeRenderer;
        private static double averageSeconds = 0.35;
        private static long averageBytes = 100000;
        private static readonly string StatsKey = "UIR.PrefabCapture.History." + Application.dataPath.GetHashCode();
        // 检查语义或缓存结构变化时递增；普通业务脚本重新编译仍可按依赖摘要复用。
        private const int InspectionCacheVersion = 1;
        private static Dictionary<string, CaptureInspectionResult> inspectionCache = new Dictionary<string, CaptureInspectionResult>(StringComparer.Ordinal);
        private static bool inspectionCacheLoaded;
        private static bool inspectionCacheDirty;
        private static string inspectionCacheEnvironment;
        internal static string InspectionCachePath { get { return Path.Combine(Application.dataPath, "_MyTest_SLG/Editor/PrefabBatchCapture/Cache~/preflight.xml"); } }

        static PrefabCaptureJob()
        {
            // 任务期间延迟域重载；窗口关闭只请求取消，静态任务仍完成收尾与释放锁。
            EditorApplication.playModeStateChanged += state =>
            {
                if (Busy && state == PlayModeStateChange.ExitingEditMode)
                { Cancel(); EditorApplication.isPlaying = false; }
            };
            EditorApplication.wantsToQuit += () =>
            {
                if (!Busy) return true;
                Cancel(); Message = "正在保存已完成结果；完成后可再次退出 Unity。"; Notify(); return false;
            };
            // 用户保存或切换场景时先恢复临时屏蔽，避免把截图期间的组件状态写进场景。
            EditorSceneManager.sceneSaving += (scene, path) => Cancel();
            EditorSceneManager.sceneClosing += (scene, removing) => Cancel();
            EditorSceneManager.activeSceneChangedInEditMode += (oldScene, newScene) => Cancel();
        }

        public static void Invalidate()
        {
            if (!Busy) { Ready = false; Notify(); }
        }

        public static void Cancel()
        {
            if (!Busy || Cancelling) return;
            Cancelling = true; cancellation?.Cancel();
            activeRenderer?.EndPreparation();
            Message = "正在取消：等待当前不可拆分操作完成并保存已有结果……"; Notify();
        }

        private static void Begin()
        {
            Busy = true; Ready = false; Cancelling = false; Error = null; Completed = 0;
            cancellation = new CancellationTokenSource();
            EditorApplication.LockReloadAssemblies(); lifecycleLocked = true;
        }

        private static void End()
        {
            Busy = false; Cancelling = false;
            cancellation?.Dispose(); cancellation = null;
            if (lifecycleLocked) { lifecycleLocked = false; EditorApplication.UnlockReloadAssemblies(); }
            Notify();
        }

        public static async void Preflight(CaptureSettings input)
        {
            if (Busy) return;
            try { Validate(input); }
            catch (Exception error) { Ready = false; Error = error.Message; Notify(); return; }
            Begin(); Items.Clear(); Total = 0; ValidCount = 0; ExistingOutput = false; previousManifest = null; PriorRecordError = null;
            PreflightCheckedCount = 0; PreflightReusedCount = 0;
            PreflightCacheWarning = null;
            settingsJson = CaptureConfigurationJson(input);
            checkedSettings = JsonUtility.FromJson<CaptureSettings>(settingsJson);
            // Unity 反序列化可能把缺失的 List 字段初始化为空；显式绑定本次已验证的目录。
            checkedSettings.sourceFolders = new List<string>(input.GetSourceFolders());
            checkedSettings.targetCanvas = input.targetCanvas;
            CaptureSettings settings = checkedSettings;
            string projectRoot = Path.GetDirectoryName(Application.dataPath);
            string[] absoluteSources = settings.GetSourceFolders().Select(folder => Path.GetFullPath(Path.Combine(projectRoot, folder))
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)).ToArray();
            string workbook = Path.GetFullPath(settings.workbookPath);
            PngDirectory = Path.Combine(Path.GetDirectoryName(workbook), GetPngFolderName(settings));
            CancellationToken token = cancellation.Token;
            try
            {
                Message = "读取本地预检缓存……"; Notify();
                await LoadInspectionCache();
                token.ThrowIfCancellationRequested();
                Message = "后台扫描 Prefab 文件……"; Notify();
                string[] paths = await Task.Run(() => Scan(absoluteSources, projectRoot, token), token);
                token.ThrowIfCancellationRequested();
                var output = await Task.Run(() => new
                {
                    Exists = File.Exists(workbook) || File.Exists(PrefabCaptureOutput.ManifestPath(workbook)),
                    ImagesExist = Directory.Exists(PngDirectory) && Directory.EnumerateFileSystemEntries(PngDirectory).Any()
                }, token);
                try { previousManifest = await Task.Run(() => PrefabCaptureOutput.Load(workbook), token); }
                catch (InvalidOperationException error) { PriorRecordError = "续作记录无法解析，请选择覆盖或另存：" + error.GetBaseException().Message; }
                ExistingOutput = output.Exists || output.ImagesExist;
                averageSeconds = previousManifest != null && previousManifest.AverageSeconds > 0
                    ? previousManifest.AverageSeconds : EditorPrefs.GetFloat(StatsKey + ".Seconds", 0.35f);
                float historicalPixels = EditorPrefs.GetFloat(StatsKey + ".Pixels", 512 * 512);
                averageBytes = (long)(EditorPrefs.GetFloat(StatsKey + ".Bytes", 100000) * settings.width * settings.height / historicalPixels);
                Total = paths.Length;
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var dependencyHashes = new Dictionary<string, string>(StringComparer.Ordinal);
                var frameTimer = Stopwatch.StartNew();
                bool inspectedThisFrame = false;
                for (int i = 0; i < paths.Length; ++i)
                {
                    // 新检查仍每帧最多加载一个资产；缓存命中按约 4ms 时间片推进，避免逐项空等一帧。
                    if (i == 0 || inspectedThisFrame || frameTimer.Elapsed.TotalMilliseconds >= 4)
                    {
                        await NextFrame(); frameTimer.Restart(); inspectedThisFrame = false;
                    }
                    token.ThrowIfCancellationRequested();
                    string guid = AssetDatabase.AssetPathToGUID(paths[i]);
                    if (!string.IsNullOrEmpty(guid) && !seen.Add(guid)) { Completed = i + 1; continue; }
                    var item = new PreflightItem { Row = new CaptureRow
                    {
                        Number = Items.Count + 1, Guid = guid, AssetPath = paths[i], Name = Path.GetFileNameWithoutExtension(paths[i]), Status = "待处理"
                    } };
                    bool reused = false;
                    try
                    {
                        if (string.IsNullOrEmpty(guid)) throw new InvalidOperationException("资产尚未导入，无法取得 GUID。");
                        item.Row.DependencyHash = ReadDependencyHash(paths[i], dependencyHashes);
                        if (inspectionCache.TryGetValue(guid, out CaptureInspectionResult cached) && cached.DependencyHash == item.Row.DependencyHash
                            && cached.DependencyHashes.SequenceEqual(await ReadDependencyHashes(cached.DependencyPaths, dependencyHashes, frameTimer, token)))
                        {
                            item.Problem = cached.Problem;
                            reused = true;
                        }
                        else
                        {
                            inspectedThisFrame = true;
                            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(paths[i]);
                            if (prefab == null) throw new InvalidOperationException("Prefab 加载失败。");
                            Inspect(prefab, item);
                            // 根资产摘要可能未随引用材质内容变化；记录所有依赖各自的摘要，防止复用过期结论。
                            string[] dependencies = AssetDatabase.GetDependencies(paths[i], true);
                            inspectionCache[guid] = new CaptureInspectionResult
                            {
                                Guid = guid, DependencyHash = item.Row.DependencyHash, Problem = item.Problem, DependencyPaths = dependencies,
                                DependencyHashes = await ReadDependencyHashes(dependencies, dependencyHashes, frameTimer, token)
                            };
                            inspectionCacheDirty = true;
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception error)
                    {
                        item.Problem = error.Message;
                        // 加载或检查异常可能是暂时失败，下次必须重试，不能将异常固化到缓存。
                        if (!string.IsNullOrEmpty(guid) && inspectionCache.Remove(guid)) inspectionCacheDirty = true;
                    }
                    if (reused) ++PreflightReusedCount;
                    else ++PreflightCheckedCount;
                    item.Row.PngPath = Path.Combine(PngDirectory, MakePngName(item.Row));
                    Items.Add(item); Completed = i + 1;
                    if (string.IsNullOrEmpty(item.Problem)) ++ValidCount;
                    Message = "预检 " + Completed + "/" + Total + "：" + item.Row.Name + "（复用 " + PreflightReusedCount + "）";
                    EstimatedSeconds = ValidCount * averageSeconds + 2;
                    EstimatedBytes = ValidCount * averageBytes * 2;
                    RemainingSeconds = Math.Max(0, Total - Completed) * 0.05;
                    Notify();
                }
                token.ThrowIfCancellationRequested();
                Total = Items.Count; Completed = Items.Count;
                Ready = Items.Count > 0;
                Message = "预检完成：" + Items.Count + " 个 Prefab，有效 " + ValidCount + "，问题 " + (Items.Count - ValidCount)
                    + "，新检查 " + PreflightCheckedCount + "，复用 " + PreflightReusedCount
                    + "。估算使用历史平均值（首次为粗估），包含 PNG 与 XLSX 内嵌图片。";
                RemainingSeconds = 0;
            }
            catch (OperationCanceledException) { Message = "预检已取消；请重新预检后开始。"; }
            catch (Exception error) { Error = error.Message; Message = "预检失败。"; }
            finally
            {
                // 取消也保存已完成的检查，锁保持到后台原子写入结束，避免域重载或退出打断缓存。
                try { await SaveInspectionCache(); }
                finally { End(); }
            }
        }

        private static async Task LoadInspectionCache()
        {
            string path = InspectionCachePath;
            string project = Application.dataPath;
            string environment = Application.unityVersion + "|" + EditorUserBuildSettings.activeBuildTarget;
            if (inspectionCacheLoaded && inspectionCacheEnvironment == environment) return;
            // 同一编辑器进程切换构建平台时也重新校验本地缓存头，避免给旧内存结果换上新环境标识。
            inspectionCacheDirty = false;
            inspectionCacheEnvironment = environment;
            try
            {
                inspectionCache = await Task.Run(() =>
                {
                    var result = new Dictionary<string, CaptureInspectionResult>(StringComparer.Ordinal);
                    CaptureInspectionCache saved = PrefabCaptureOutput.LoadInspectionCache(path);
                    if (saved == null || saved.Version != InspectionCacheVersion || saved.ProjectPath != project || saved.Environment != environment)
                        return result;
                    foreach (CaptureInspectionResult entry in saved.Entries ?? new List<CaptureInspectionResult>())
                    {
                        if (entry == null || string.IsNullOrEmpty(entry.Guid) || string.IsNullOrEmpty(entry.DependencyHash)
                            || entry.DependencyPaths == null || entry.DependencyHashes == null || entry.DependencyPaths.Length == 0
                            || entry.DependencyPaths.Length != entry.DependencyHashes.Length
                            || entry.DependencyPaths.Any(string.IsNullOrEmpty) || entry.DependencyHashes.Any(string.IsNullOrEmpty)) continue;
                        result[entry.Guid] = entry;
                    }
                    return result;
                });
            }
            catch (Exception error)
            {
                inspectionCache.Clear(); inspectionCacheDirty = true;
                PreflightCacheWarning = "本地预检缓存读取失败，本次重新检查并重建缓存：" + error.GetBaseException().Message;
            }
            inspectionCacheLoaded = true;
        }

        private static async Task SaveInspectionCache()
        {
            if (!inspectionCacheLoaded || !inspectionCacheDirty) return;
            string path = InspectionCachePath;
            var saved = new CaptureInspectionCache
            {
                Version = InspectionCacheVersion, ProjectPath = Application.dataPath,
                Environment = inspectionCacheEnvironment
            };
            try
            {
                // Busy 期间不会开启下一轮预检；在后台创建快照并写入，主线程不遍历或序列化整份缓存。
                await Task.Run(() =>
                {
                    saved.Entries = inspectionCache.Values.ToList();
                    PrefabCaptureOutput.SaveInspectionCache(path, saved);
                });
                inspectionCacheDirty = false;
            }
            catch (Exception error)
            { PreflightCacheWarning = "本地预检缓存保存失败，本次仍可使用内存结果：" + error.GetBaseException().Message; }
        }

        private static string ReadDependencyHash(string path, Dictionary<string, string> hashes)
        {
            if (!hashes.TryGetValue(path, out string hash))
            {
                hash = AssetDatabase.GetAssetDependencyHash(path).ToString();
                hashes.Add(path, hash);
            }
            return hash;
        }

        private static async Task<string[]> ReadDependencyHashes(string[] paths, Dictionary<string, string> hashes, Stopwatch frameTimer, CancellationToken token)
        {
            var result = new string[paths.Length];
            for (int i = 0; i < paths.Length; ++i)
            {
                if (frameTimer.Elapsed.TotalMilliseconds >= 4) { await NextFrame(); frameTimer.Restart(); }
                token.ThrowIfCancellationRequested();
                // 同一轮预检共享依赖只取一次摘要，大量 UI 共用的图集、材质无需重复查询。
                result[i] = ReadDependencyHash(paths[i], hashes);
            }
            return result;
        }

        private static string[] Scan(string[] sources, string projectRoot, CancellationToken token)
        {
            var stack = new Stack<string>(sources); var paths = new List<string>();
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (stack.Count > 0)
            {
                token.ThrowIfCancellationRequested(); string directory = stack.Pop();
                // 父子目录或重复目录仅枚举一次，避免重复统计和重复加载同一资产。
                if (!visited.Add(directory)) continue;
                foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
                {
                    token.ThrowIfCancellationRequested();
                    if (Path.GetExtension(file).Equals(".prefab", StringComparison.OrdinalIgnoreCase))
                        paths.Add(file.Substring(projectRoot.Length + 1).Replace('\\', '/'));
                }
                foreach (string child in Directory.EnumerateDirectories(directory))
                {
                    // 不跟随 junction/symlink，防止递归循环或扫描越过所选目录。
                    if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0) stack.Push(child);
                }
            }
            paths.Sort(StringComparer.Ordinal);
            return paths.ToArray();
        }

        private static void Inspect(GameObject prefab, PreflightItem item)
        {
            // 本工具面向界面资产，防止把目录中的纯模型当作可截图界面。
            if (!(prefab.transform is RectTransform) && prefab.GetComponentInChildren<Canvas>(true) == null)
            { item.Problem = "非 UI 预制体：没有 RectTransform 根节点或 Canvas"; return; }
            int missing = 0;
            foreach (Transform transform in prefab.GetComponentsInChildren<Transform>(true))
                missing += GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(transform.gameObject);
            if (missing > 0) { item.Problem = "缺失脚本 " + missing + " 个"; return; }
            bool visual = prefab.GetComponentsInChildren<Renderer>(true).Any(renderer =>
                renderer.enabled && ActiveInPrefab(renderer.transform, prefab.transform) && HasStaticGeometry(renderer));
            visual |= prefab.GetComponentsInChildren<Graphic>(true).Any(graphic => graphic.enabled && ActiveInPrefab(graphic.transform, prefab.transform));
            visual |= prefab.GetComponentsInChildren<Terrain>(true).Any(terrain => terrain.enabled && terrain.terrainData != null && ActiveInPrefab(terrain.transform, prefab.transform));
            if (!visual) { item.Problem = "无启用的静态可渲染内容（粒子和 Trail 不计入）"; return; }
        }

        private static bool ActiveInPrefab(Transform transform, Transform prefabRoot)
        {
            // 截图时仅强制激活临时实例的根节点，子节点仍遵循资产中原有的开关。
            for (; transform != null && transform != prefabRoot; transform = transform.parent)
                if (!transform.gameObject.activeSelf) return false;
            return true;
        }

        private static bool HasStaticGeometry(Renderer renderer)
        {
            if (renderer is ParticleSystemRenderer || renderer is TrailRenderer) return false;
            if (renderer is SkinnedMeshRenderer skinned) return skinned.sharedMesh != null;
            if (renderer is MeshRenderer) { var mesh = renderer.GetComponent<MeshFilter>(); return mesh != null && mesh.sharedMesh != null; }
            if (renderer is SpriteRenderer sprite) return sprite.sprite != null;
            if (renderer is LineRenderer line) return line.positionCount > 1;
            return true;
        }

        public static async void Run(CaptureSettings input, ExistingOutputMode mode)
        {
            if (Busy || !Ready) return;
            if (settingsJson != CaptureConfigurationJson(input) || checkedSettings.targetCanvas != input.targetCanvas)
            { Ready = false; Error = "配置已变化，请重新预检。"; Notify(); return; }
            try { Validate(input); }
            catch (Exception error) { Error = error.Message; Notify(); return; }
            if (mode == ExistingOutputMode.SaveAs) { Error = "请先选择新的 XLSX 路径并重新预检。"; Notify(); return; }
            Begin(); Total = Items.Count;
            var timer = Stopwatch.StartNew();
            CaptureSettings settings = checkedSettings;
            CaptureManifest manifest = null;
            bool outputPrepared = false;
            PrefabCaptureRenderer renderer = null;
            CancellationToken token = cancellation.Token;
            int captured = 0;
            long pngBytes = 0;
            double captureSeconds = 0;
            string completedWorkbook = null;
            try
            {
                string workbook = Path.GetFullPath(settings.workbookPath);
                string signature = Hash(settingsJson);
                Message = "检查输出目录与续作记录……"; Notify();
                // 再读一次磁盘；预检之后用户可能移动文件或由其他程序生成同名输出。
                CaptureManifest prior = mode == ExistingOutputMode.Resume
                    ? await Task.Run(() => PrefabCaptureOutput.Load(workbook), token) : null;
                manifest = new CaptureManifest
                {
                    Signature = signature, WorkbookPath = workbook, PngDirectory = PngDirectory,
                    Width = settings.width, Height = settings.height, ThumbnailSize = settings.thumbnailSize,
                    SourceFolders = new List<string>(settings.GetSourceFolders())
                };
                var reusable = await Task.Run(() => PrepareOutput(manifest, prior, mode), token);
                outputPrepared = true;
                token.ThrowIfCancellationRequested();
                renderer = new PrefabCaptureRenderer(settings);
                activeRenderer = renderer;
                for (int i = 0; i < Items.Count; ++i)
                {
                    await NextFrame(); token.ThrowIfCancellationRequested();
                    PreflightItem item = Items[i];
                    CaptureRow row = CopyRow(item.Row);
                    Message = "截图 " + (i + 1) + "/" + Total + "：" + row.Name; Notify();
                    var itemTimer = Stopwatch.StartNew();
                    byte[] pixels = null;
                    try
                    {
                        if (!string.IsNullOrEmpty(item.Problem)) { row.Status = "跳过"; row.Error = item.Problem; }
                        else if (AssetDatabase.GetAssetDependencyHash(row.AssetPath).ToString() != row.DependencyHash)
                        { row.Status = "失败"; row.Error = "资产或依赖在预检后变化，请重新预检。"; }
                        else if (mode == ExistingOutputMode.Resume && reusable.TryGetValue(row.Guid, out CaptureRow old)
                            && old.DependencyHash == row.DependencyHash && old.PngPath == row.PngPath)
                        { row.Status = "成功"; row.PngBytes = old.PngBytes; }
                        else
                        {
                            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(row.AssetPath);
                            if (prefab == null) throw new InvalidOperationException("Prefab 加载失败。");
                            renderer.Load(prefab);
                            await NextFrame(); token.ThrowIfCancellationRequested();
                            await NextFrame(); token.ThrowIfCancellationRequested();
                            pixels = await PrefabBatchCaptureWindow.CaptureOnRepaint(renderer.CapturePixels, token);
                            // 不丢弃已经回读完成的这一项；取消后也把它落盘，再结束循环。
                            row.Status = "成功";
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception error) { row.Status = "失败"; row.Error = error.GetBaseException().Message; }
                    byte[] capturedPixels = pixels;
                    await Task.Run(() =>
                    {
                        if (capturedPixels != null)
                        {
                            if (settings.flipVertically) FlipRows(capturedPixels, settings.width, settings.height);
                            // Unity 文档声明 EncodeArrayToPNG 线程安全；不访问纹理或场景对象。
                            byte[] png = ImageConversion.EncodeArrayToPNG(capturedPixels, GraphicsFormat.R8G8B8A8_UNorm,
                                (uint)settings.width, (uint)settings.height);
                            PrefabCaptureOutput.WritePng(row.PngPath, png);
                            row.PngBytes = png.Length;
                        }
                        // 续作时保留尚未遍历到的历史成功项，避免再次取消后丢掉其登记信息。
                        int existing = manifest.Rows.FindIndex(saved => saved.AssetPath == row.AssetPath);
                        if (existing >= 0) manifest.Rows[existing] = row;
                        else manifest.Rows.Add(row);
                        manifest.Rows.Sort((left, right) => left.Number.CompareTo(right.Number));
                        PrefabCaptureOutput.SaveManifest(manifest);
                    });
                    if (capturedPixels != null)
                    { ++captured; pngBytes += row.PngBytes; captureSeconds += itemTimer.Elapsed.TotalSeconds; }
                    Completed = i + 1;
                    double perItem = captured > 0 ? captureSeconds / captured : averageSeconds;
                    RemainingSeconds = Math.Max(0, Total - Completed) * perItem + 2;
                    Notify();
                }
                Message = "截图完成，后台生成 Excel……";
            }
            catch (OperationCanceledException) { Message = "已取消，正在保存已完成的表格行……"; }
            catch (Exception error) { Error = error.GetBaseException().Message; Message = "任务中断，正在保留已有结果……"; }
            finally
            {
                try { renderer?.Dispose(); }
                catch (Exception cleanupError)
                {
                    Error = (Error == null ? "" : Error + "\n") + "预览清理异常：" + cleanupError.GetBaseException().Message;
                    Debug.LogException(cleanupError);
                }
                finally { activeRenderer = null; }
                if (outputPrepared && manifest != null && manifest.Rows.Count > 0)
                {
                    Notify();
                    try
                    {
                        manifest.AverageSeconds = captured > 0 ? captureSeconds / captured : averageSeconds;
                        await Task.Run(() => { PrefabCaptureOutput.SaveManifest(manifest); PrefabCaptureOutput.WriteWorkbook(manifest); });
                        if (captured > 0)
                        {
                            EditorPrefs.SetFloat(StatsKey + ".Seconds", (float)manifest.AverageSeconds);
                            EditorPrefs.SetFloat(StatsKey + ".Bytes", (float)pngBytes / captured);
                            EditorPrefs.SetFloat(StatsKey + ".Pixels", settings.width * settings.height);
                        }
                        Message = (token.IsCancellationRequested ? "已取消，" : "已结束，") + "保留 " + manifest.Rows.Count
                            + " 行，成功 " + manifest.Rows.Count(row => row.Status == "成功") + "，耗时 " + timer.Elapsed.TotalSeconds.ToString("F1")
                            + " 秒。XLSX：" + manifest.WorkbookPath;
                        if (!token.IsCancellationRequested && string.IsNullOrEmpty(Error) && Completed == Total)
                            completedWorkbook = manifest.WorkbookPath;
                    }
                    catch (Exception error)
                    {
                        Error = (Error == null ? "" : Error + "\n") + "导出失败：" + error.GetBaseException().Message;
                        Message = "PNG 和已写入的续作记录保留；关闭占用输出文件的程序后重新预检并续作。";
                    }
                }
                else if (token.IsCancellationRequested) Message = "已取消，尚无已完成的行。";
                RemainingSeconds = 0; Ready = false; End();
                if (completedWorkbook != null)
                {
                    try { WorkbookCompleted?.Invoke(completedWorkbook); }
                    catch (Exception error) { Debug.LogException(error); }
                }
            }
        }

        private static Dictionary<string, CaptureRow> PrepareOutput(CaptureManifest current, CaptureManifest prior, ExistingOutputMode mode)
        {
            bool exists = File.Exists(current.WorkbookPath) || File.Exists(PrefabCaptureOutput.ManifestPath(current.WorkbookPath));
            if (mode == ExistingOutputMode.Resume && exists && prior == null)
                throw new InvalidOperationException("已有表格缺少本工具的 .capture.xml，不能安全续作，请选择覆盖或另存。");
            if (mode == ExistingOutputMode.Resume && prior != null && (prior.Version != 1 || prior.Signature != current.Signature
                || !string.Equals(prior.WorkbookPath, current.WorkbookPath, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(prior.PngDirectory, current.PngDirectory, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("续作配置与原任务不同，请恢复原配置，或选择覆盖/另存。");
            Directory.CreateDirectory(Path.GetDirectoryName(current.WorkbookPath));
            Directory.CreateDirectory(current.PngDirectory);
            var reusable = new Dictionary<string, CaptureRow>(StringComparer.Ordinal);
            if (mode == ExistingOutputMode.Resume && prior != null)
            {
                foreach (CaptureRow row in prior.Rows)
                {
                    if (row.Status == "成功" && !string.IsNullOrEmpty(row.Guid) && File.Exists(row.PngPath)
                        && new FileInfo(row.PngPath).Length == row.PngBytes) reusable[row.Guid] = row;
                }
            }
            // 未登记的同名 PNG 不属于本次续作，必须显式选择覆盖才允许替换。
            if (mode == ExistingOutputMode.Resume)
            {
                var owned = new HashSet<string>((prior?.Rows ?? new List<CaptureRow>()).Select(row => row.PngPath), StringComparer.OrdinalIgnoreCase);
                foreach (PreflightItem item in Items)
                    if (File.Exists(item.Row.PngPath) && !owned.Contains(item.Row.PngPath))
                        throw new IOException("PNG 已存在且不属于续作记录：" + item.Row.PngPath);
                foreach (PreflightItem item in Items)
                {
                    CaptureRow saved = prior?.Rows.FirstOrDefault(row => row.AssetPath == item.Row.AssetPath && row.Guid == item.Row.Guid);
                    if (saved != null)
                    {
                        CaptureRow row = CopyRow(item.Row);
                        if (!string.IsNullOrEmpty(item.Problem)) { row.Status = "跳过"; row.Error = item.Problem; }
                        else if (reusable.ContainsKey(row.Guid) && saved.DependencyHash == row.DependencyHash && saved.PngPath == row.PngPath)
                        { row.Status = "成功"; row.PngBytes = saved.PngBytes; }
                        else { row.Status = "待重新截图"; row.Error = "资产、图片或上次处理状态需要重新检查"; }
                        current.Rows.Add(row);
                    }
                }
            }
            return reusable;
        }

        private static CaptureRow CopyRow(CaptureRow row)
        {
            return new CaptureRow { Number = row.Number, Guid = row.Guid, Name = row.Name, AssetPath = row.AssetPath,
                DependencyHash = row.DependencyHash, PngPath = row.PngPath, Status = "待处理" };
        }

        private static void FlipRows(byte[] bytes, int width, int height)
        {
            int stride = width * 4; var temporary = new byte[stride];
            for (int y = 0; y < height / 2; ++y)
            {
                int top = y * stride, bottom = (height - 1 - y) * stride;
                Buffer.BlockCopy(bytes, top, temporary, 0, stride);
                Buffer.BlockCopy(bytes, bottom, bytes, top, stride);
                Buffer.BlockCopy(temporary, 0, bytes, bottom, stride);
            }
        }

        private static string MakePngName(CaptureRow row)
        {
            var invalid = Path.GetInvalidFileNameChars();
            string name = new string(row.Name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).TrimEnd('.', ' ');
            if (name.Length > 70) name = name.Substring(0, 70);
            string suffix = string.IsNullOrEmpty(row.Guid) ? "invalid" : row.Guid.Substring(0, 8);
            return row.Number.ToString("D5") + "_" + name + "_" + suffix + ".png";
        }

        internal static string GetPngFolderName(CaptureSettings settings)
        { return string.IsNullOrWhiteSpace(settings.pngFolderName) ? Path.GetFileNameWithoutExtension(settings.workbookPath) : settings.pngFolderName.Trim(); }

        private static string Hash(string value)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-", "");
        }

        private static void Validate(CaptureSettings settings)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                throw new InvalidOperationException("仅支持未运行、未编译时使用。");
            if (PrefabStageUtility.GetCurrentPrefabStage() != null) throw new InvalidOperationException("请退出 Prefab 编辑模式，在普通场景中执行。");
            settings.ResolveTargetCanvas();
            if (!string.IsNullOrEmpty(settings.targetCanvasId) && settings.targetCanvas == null)
                throw new ArgumentException("指定 Canvas 不可用，请打开对应场景后重新指定或清除指定。");
            if (settings.targetCanvas != null)
            {
                Canvas canvas = settings.targetCanvas;
                if (EditorUtility.IsPersistent(canvas) || !canvas.gameObject.scene.IsValid() || !canvas.gameObject.scene.isLoaded)
                    throw new ArgumentException("请指定已打开场景中的 Canvas，不能指定 Prefab 资产。");
                if (!canvas.gameObject.activeInHierarchy || !canvas.enabled || !canvas.rootCanvas.enabled)
                    throw new ArgumentException("指定 Canvas 及其根 Canvas 必须处于激活、启用状态。");
                Canvas rootCanvas = canvas.rootCanvas;
                if (rootCanvas.renderMode != RenderMode.ScreenSpaceOverlay && rootCanvas.worldCamera != null
                    && !rootCanvas.worldCamera.isActiveAndEnabled)
                    throw new ArgumentException("指定 Canvas 使用的相机必须处于激活、启用状态。");
            }
            string[] sourceFolders = settings.GetSourceFolders().ToArray();
            if (sourceFolders.Length == 0) throw new ArgumentException("请至少添加一个扫描文件夹。");
            for (int i = 0; i < sourceFolders.Length; ++i)
            {
                string folder = sourceFolders[i];
                if (string.IsNullOrWhiteSpace(folder) || !AssetDatabase.IsValidFolder(folder)
                    || !(folder == "Assets" || folder.StartsWith("Assets/", StringComparison.Ordinal)))
                    throw new ArgumentException("第 " + (i + 1) + " 个扫描目录必须是项目 Assets 下的有效文件夹。");
            }
            if (string.IsNullOrWhiteSpace(settings.workbookPath) || !Path.IsPathRooted(settings.workbookPath)
                || !Path.GetExtension(settings.workbookPath).Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("请选择 .xlsx 文件的完整输出路径。");
            string name = GetPngFolderName(settings);
            if (string.IsNullOrWhiteSpace(name) || name == "." || name == ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || name.EndsWith(".", StringComparison.Ordinal)) throw new ArgumentException("PNG 文件夹名不能包含路径分隔符或非法字符。");
            if (settings.width < 16 || settings.height < 16 || settings.width > 4096 || settings.height > 4096)
                throw new ArgumentException("截图宽高范围为 16–4096。");
            if (settings.width > SystemInfo.maxTextureSize || settings.height > SystemInfo.maxTextureSize)
                throw new ArgumentException("截图尺寸超出当前设备最大纹理尺寸。");
            if (float.IsNaN(settings.uiReferenceResolution.x) || float.IsInfinity(settings.uiReferenceResolution.x)
                || float.IsNaN(settings.uiReferenceResolution.y) || float.IsInfinity(settings.uiReferenceResolution.y)
                || settings.uiReferenceResolution.x <= 0 || settings.uiReferenceResolution.y <= 0
                || !Enum.IsDefined(typeof(CanvasScaler.ScreenMatchMode), settings.uiScreenMatchMode)
                || float.IsNaN(settings.uiMatchWidthOrHeight) || settings.uiMatchWidthOrHeight < 0 || settings.uiMatchWidthOrHeight > 1)
                throw new ArgumentException("UI 参考分辨率必须为正数，宽高匹配值范围为 0–1。");
            if (settings.nearClip <= 0 || settings.farClip <= settings.nearClip || settings.orthographicSize <= 0
                || settings.fieldOfView < 1 || settings.fieldOfView > 179 || settings.lightIntensity < 0)
                throw new ArgumentException("请检查相机裁剪距离、缩放、视野和灯光强度。");
            if (!SystemInfo.supportsAsyncGPUReadback) throw new NotSupportedException("当前设备不支持异步 GPU 回读。");
        }

        private static Task NextFrame()
        {
            var completion = new TaskCompletionSource<bool>();
            EditorApplication.CallbackFunction callback = null;
            callback = () => { EditorApplication.update -= callback; completion.TrySetResult(true); };
            EditorApplication.update += callback;
            return completion.Task;
        }

        internal static string CaptureConfigurationJson(CaptureSettings settings)
        {
            // 自动打开只影响交付动作，切换该开关无需重新预检，也不影响已有图片续作。
            var configuration = JsonUtility.FromJson<CaptureSettings>(JsonUtility.ToJson(settings));
            configuration.openExcelWhenFinished = false;
            // 目录顺序和重复选择不影响续作；单目录仍使用旧字段，兼容已有清单。
            string[] folders = settings.GetSourceFolders().Distinct(StringComparer.Ordinal).OrderBy(folder => folder, StringComparer.Ordinal).ToArray();
            configuration.sourceFolder = folders.Length == 1 ? folders[0] : "";
            configuration.sourceFolders = folders.Length == 1 ? null : new List<string>(folders);
            return JsonUtility.ToJson(configuration).Replace(",\"openExcelWhenFinished\":false", "")
                .Replace(",\"targetCanvasId\":\"\"", "")
                .Replace(",\"sourceFolders\":[]", "").Replace(",\"sourceFolders\":null", "");
        }

        private static void Notify()
        {
            try { Changed?.Invoke(); }
            catch (Exception error) { Debug.LogException(error); }
        }
    }
}
