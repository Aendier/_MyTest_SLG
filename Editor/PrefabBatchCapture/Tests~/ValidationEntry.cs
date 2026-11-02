using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UIR.EditorTools.PrefabCapture;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Object = UnityEngine.Object;

// 只复制到独立验证工程运行，不加入用户工程的编译或初始化流程。
public static class PrefabCaptureValidationEntry
{
    private const string ReloadCheckKey = "UIR.PrefabCapture.Validation.Reload";
    private static string PersistentSettingsPath { get { return Path.Combine(Path.GetDirectoryName(PrefabCaptureJob.InspectionCachePath), "validation-settings.json"); } }

    public static async void Run()
    {
        try
        {
            await Validate();
            Debug.Log("PREFAB_CAPTURE_VALIDATION_PASSED");
            EditorApplication.Exit(0);
        }
        catch (Exception error)
        {
            Debug.LogException(error);
            Debug.LogError("PREFAB_CAPTURE_VALIDATION_FAILED");
            EditorApplication.Exit(1);
        }
    }

    private static async Task Validate()
    {
        // 只清理本工具独立验证工程的测试缓存，不接触当前用户工程。
        Require(Application.dataPath.Replace('\\', '/').EndsWith("/Tests~/.validation~/Project/Assets", StringComparison.Ordinal), "必须在独立验证工程运行");
        if (File.Exists(PrefabCaptureJob.InspectionCachePath)) File.Delete(PrefabCaptureJob.InspectionCachePath);
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        Directory.CreateDirectory("Assets/Fixtures/Nested");
        AssetDatabase.Refresh();
        var material = new Material(Shader.Find("Unlit/Color")) { color = Color.red };
        AssetDatabase.CreateAsset(material, "Assets/Red.mat");
        // 沿用历史样本路径，内容改为无根 Canvas 的 UI，验证取消与续作时真实保留图片。
        var cube = new GameObject("Panel", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        ((RectTransform)cube.transform).sizeDelta = new Vector2(64, 64);
        cube.GetComponent<Image>().color = Color.red;
        cube.AddComponent<CaptureActivationProbe>();
        var cubeAsset = PrefabUtility.SaveAsPrefabAsset(cube, "Assets/Fixtures/01_Cube.prefab");
        PrefabUtility.SaveAsPrefabAsset(cube, "Assets/Fixtures/Nested/01_Cube.prefab");
        Object.DestroyImmediate(cube);
        var variant = (GameObject)PrefabUtility.InstantiatePrefab(cubeAsset);
        variant.transform.localScale = new Vector3(1.5f, 1.5f, 1.5f);
        PrefabUtility.SaveAsPrefabAsset(variant, "Assets/Fixtures/02_Variant.prefab");
        Object.DestroyImmediate(variant);
        var nested = new GameObject("Nested", typeof(RectTransform));
        ((GameObject)PrefabUtility.InstantiatePrefab(cubeAsset)).transform.SetParent(nested.transform, false);
        PrefabUtility.SaveAsPrefabAsset(nested, "Assets/Fixtures/03_Nested.prefab");
        Object.DestroyImmediate(nested);
        var empty = new GameObject("Empty");
        PrefabUtility.SaveAsPrefabAsset(empty, "Assets/Fixtures/04_Empty.prefab");
        Object.DestroyImmediate(empty);
        var inactive = (GameObject)PrefabUtility.InstantiatePrefab(cubeAsset);
        inactive.SetActive(false);
        AddImage(inactive.transform, "Hidden Blue", Color.blue, Vector2.zero, Vector2.one);
        inactive.transform.GetChild(0).gameObject.SetActive(false);
        PrefabUtility.SaveAsPrefabAsset(inactive, "Assets/Fixtures/05_Inactive.prefab");
        Object.DestroyImmediate(inactive);
        var ui = new GameObject("UI", typeof(RectTransform), typeof(Canvas));
        ui.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
        AddImage(ui.transform, "Top Red", Color.red, new Vector2(0, 0.5f), Vector2.one);
        AddImage(ui.transform, "Bottom Blue", Color.blue, Vector2.zero, new Vector2(1, 0.5f));
        PrefabUtility.SaveAsPrefabAsset(ui, "Assets/Fixtures/06_UI.prefab");
        Object.DestroyImmediate(ui);
        var orphan = new GameObject("Orphan UI", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        ((RectTransform)orphan.transform).sizeDelta = new Vector2(128, 128);
        orphan.GetComponent<Image>().color = Color.red;
        PrefabUtility.SaveAsPrefabAsset(orphan, "Assets/Fixtures/07_OrphanUI.prefab");
        Object.DestroyImmediate(orphan);
        var model = GameObject.CreatePrimitive(PrimitiveType.Cube);
        PrefabUtility.SaveAsPrefabAsset(model, "Assets/Fixtures/08_NonUI.prefab");
        Object.DestroyImmediate(model);

        // 根节点没有 Canvas、子节点却有 Canvas：仍须补充布局容器，保留拉伸锚点。
        var childCanvasRoot = new GameObject("Child Canvas Root", typeof(RectTransform));
        var childRootRect = (RectTransform)childCanvasRoot.transform;
        childRootRect.anchorMin = Vector2.zero; childRootRect.anchorMax = Vector2.one;
        childRootRect.sizeDelta = Vector2.zero;
        AddImage(childCanvasRoot.transform, "Top Red", Color.red, new Vector2(0, 0.5f), Vector2.one);
        var childCanvas = new GameObject("Nested Canvas", typeof(RectTransform), typeof(Canvas));
        childCanvas.transform.SetParent(childCanvasRoot.transform, false);
        var childCanvasRect = (RectTransform)childCanvas.transform;
        childCanvasRect.anchorMin = Vector2.zero; childCanvasRect.anchorMax = Vector2.one;
        childCanvasRect.offsetMin = childCanvasRect.offsetMax = Vector2.zero;
        AddImage(childCanvas.transform, "Bottom Blue", Color.blue, Vector2.zero, new Vector2(1, 0.5f));
        PrefabUtility.SaveAsPrefabAsset(childCanvasRoot, "Assets/Fixtures/09_ChildCanvas.prefab");
        Object.DestroyImmediate(childCanvasRoot);

        var anchored = new GameObject("Anchored UI", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        var anchoredRect = (RectTransform)anchored.transform;
        anchoredRect.anchorMin = anchoredRect.anchorMax = anchoredRect.pivot = Vector2.one;
        anchoredRect.sizeDelta = new Vector2(32, 32); anchoredRect.anchoredPosition = new Vector2(-8, -12);
        anchored.GetComponent<Image>().color = Color.red;
        PrefabUtility.SaveAsPrefabAsset(anchored, "Assets/Fixtures/10_AnchoredUI.prefab");
        Object.DestroyImmediate(anchored);

        var scaled = new GameObject("Own Scaler", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
        scaled.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
        var ownScaler = scaled.GetComponent<CanvasScaler>();
        ownScaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        ownScaler.referenceResolution = new Vector2(256, 512);
        ownScaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;
        AddImage(scaled.transform, "Centered", Color.red, Vector2.one * 0.5f, Vector2.one * 0.5f);
        ((RectTransform)scaled.transform.GetChild(0)).sizeDelta = new Vector2(128, 128);
        PrefabUtility.SaveAsPrefabAsset(scaled, "Assets/Fixtures/11_OwnScaler.prefab");
        Object.DestroyImmediate(scaled);
        var originalCamera = new GameObject("Original Camera", typeof(Camera)).GetComponent<Camera>();
        var originalLight = new GameObject("Original Light", typeof(Light)).GetComponent<Light>();
        var originalCube = GameObject.CreatePrimitive(PrimitiveType.Cube);
        var originalCanvas = new GameObject("Original Canvas", typeof(RectTransform), typeof(Canvas)).GetComponent<Canvas>();
        originalCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
        AddImage(originalCanvas.transform, "Scene Green", Color.green, Vector2.zero, Vector2.one);
        originalLight.cullingMask = 123;
        EditorSceneManager.SaveScene(SceneManager.GetActiveScene(), "Assets/Validation.unity");
        bool wasDirty = SceneManager.GetActiveScene().isDirty;
        var sceneRoots = SceneManager.GetActiveScene().GetRootGameObjects().Select(item => item.GetInstanceID()).OrderBy(id => id).ToArray();
        CaptureActivationProbe.Activations = 0;
        string output = Path.GetFullPath(Path.Combine("Results", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")));
        Debug.Log("PREFAB_CAPTURE_RESULTS=" + output);
        var settings = new CaptureSettings { sourceFolder = "Assets/Fixtures", workbookPath = Path.Combine(output, "capture.xlsx"),
            width = 128, height = 256, uiReferenceResolution = new Vector2(128, 256), orthographicSize = 1.5f, transparent = true };
        int notifications = 0;
        Action<string> onWorkbook = path => { Require(File.Exists(path) && !PrefabCaptureJob.Busy, "完成事件早于文件写入或资源释放"); ++notifications; };
        PrefabCaptureJob.WorkbookCompleted += onWorkbook;
        PrefabCaptureJob.Preflight(settings);
        await WaitIdle();
        Require(PrefabCaptureJob.Ready && PrefabCaptureJob.Items.Count == 12 && PrefabCaptureJob.ValidCount == 10,
            "预检有效/异常数量不符：" + PrefabCaptureJob.Message + " " + PrefabCaptureJob.Error);

        Action cancel = () => { if (PrefabCaptureJob.Completed >= 2) PrefabCaptureJob.Cancel(); };
        PrefabCaptureJob.Changed += cancel;
        PrefabCaptureJob.Run(settings, ExistingOutputMode.Resume);
        await WaitIdle();
        PrefabCaptureJob.Changed -= cancel;
        Require(string.IsNullOrEmpty(PrefabCaptureJob.Error), "取消阶段失败：" + PrefabCaptureJob.Error);
        CaptureManifest partial = PrefabCaptureOutput.Load(settings.workbookPath);
        Require(partial != null && partial.Rows.Count == 2, "取消没有保存部分表格");
        Require(notifications == 0, "取消触发了自动打开完成事件");
        var timestamps = partial.Rows.ToDictionary(row => row.PngPath, row => File.GetLastWriteTimeUtc(row.PngPath));
        // 旧清单的成功项可能带通用提示；续作后不应继续把它当错误输出。
        foreach (CaptureRow row in partial.Rows) row.Error = "旧版编辑器脚本提示";
        // 模拟没有目录分组信息的旧清单，续作应补齐目录并复用 PNG。
        partial.SourceFolders.Clear();
        PrefabCaptureOutput.SaveManifest(partial);
        PrefabCaptureJob.Preflight(settings); await WaitIdle();
        // 开关只决定是否打开交付文件，不应改变预检或续作身份。
        settings.openExcelWhenFinished = true;
        PrefabCaptureJob.Run(settings, ExistingOutputMode.Resume); await WaitIdle();
        Require(string.IsNullOrEmpty(PrefabCaptureJob.Error), "续作失败：" + PrefabCaptureJob.Error);
        CaptureManifest full = PrefabCaptureOutput.Load(settings.workbookPath);
        Require(full.Rows.Count == 12 && full.Rows.Count(row => row.Status == "成功") == 10, "续作后结果数量不符");
        Require(full.SourceFolders.SequenceEqual(new[] { "Assets/Fixtures" }), "续作没有补齐分 Sheet 的扫描根目录");
        Require(full.Rows.Where(row => row.Status == "成功").All(row => string.IsNullOrEmpty(row.Error)), "成功项残留通用提示");
        Require(notifications == 1, "完整导出未触发一次完成事件");
        Require(timestamps.All(pair => File.GetLastWriteTimeUtc(pair.Key) == pair.Value), "续作重新写入了已成功 PNG");
        Require(CaptureActivationProbe.Activations == 0, "编辑器业务脚本被激活");
        Require(originalCamera.enabled && originalLight.cullingMask == 123 && originalCanvas.enabled
            && !originalCube.GetComponent<Renderer>().forceRenderingOff, "原场景组件状态未恢复");
        Require(sceneRoots.SequenceEqual(SceneManager.GetActiveScene().GetRootGameObjects().Select(item => item.GetInstanceID()).OrderBy(id => id)), "场景残留临时根节点");
        Require(SceneManager.GetActiveScene().isDirty == wasDirty, "任务改变场景脏标志");

        PrefabCaptureJob.Preflight(settings); await WaitIdle();
        PrefabCaptureJob.Changed += cancel;
        PrefabCaptureJob.Run(settings, ExistingOutputMode.Resume); await WaitIdle();
        PrefabCaptureJob.Changed -= cancel;
        Require(PrefabCaptureOutput.Load(settings.workbookPath).Rows.Count == 12, "续作再次取消后丢失历史行");

        // 修改配置后默认续作必须拒绝，且旧文件字节不变。
        byte[] workbook = File.ReadAllBytes(settings.workbookPath);
        settings.width = 96;
        PrefabCaptureJob.Preflight(settings); await WaitIdle();
        PrefabCaptureJob.Run(settings, ExistingOutputMode.Resume); await WaitIdle();
        Require(!string.IsNullOrEmpty(PrefabCaptureJob.Error), "配置变化未拒绝续作");
        Require(workbook.SequenceEqual(File.ReadAllBytes(settings.workbookPath)), "拒绝续作时覆盖了旧表格");
        Require(notifications == 1, "取消或失败触发了完成事件");
        PrefabCaptureJob.WorkbookCompleted -= onWorkbook;

        await ValidateMultipleFolders(output);
        await ValidateInactiveRoots(output, originalCanvas);
        await ValidateTargetCanvas(output, originalCanvas, originalCamera);
        await ValidateIncrementalPreflight(output);
        await ValidatePersistentCache(output);
        ValidateSheetGrouping(output, full);

        // 单独验证 XML 转义和公式样式名称，以及没有图片的错误表格。
        var errors = new CaptureManifest { WorkbookPath = Path.Combine(output, "errors.xlsx"), Width = 128, Height = 128, ThumbnailSize = 128 };
        errors.Rows.Add(new CaptureRow { Number = 1, Name = "=中文 & <test> 😀", AssetPath = "Assets/错误.prefab", Status = "跳过", Error = "缺失脚本" });
        PrefabCaptureOutput.WriteWorkbook(errors);
        File.WriteAllText(Path.Combine(output, "validation.txt"), "PASS: recursive, GUID, variants, nested, static rendering, cancellation, resume, scene restore, config guard, xlsx escaping, specified Canvas hierarchy/scaling, Overlay/Camera context, completion event");
    }

    private static void ForgetMemoryCache()
    {
        // 模拟新域，不为测试增加生产代码入口；实际重启和重编译另由第二次 Unity 进程验证。
        typeof(PrefabCaptureJob).GetField("inspectionCacheLoaded", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).SetValue(null, false);
    }

    private static async Task ValidatePersistentCache(string output)
    {
        string path = PrefabCaptureJob.InspectionCachePath;
        var settings = new CaptureSettings { sourceFolders = new List<string> { "Assets/InactiveFixtures" }, workbookPath = Path.Combine(output, "persistent.xlsx") };
        Require(File.Exists(path), "预检没有生成本地缓存");
        ForgetMemoryCache();
        PrefabCaptureJob.Preflight(settings); await WaitIdle();
        Require(PrefabCaptureJob.Ready && PrefabCaptureJob.PreflightCheckedCount == 0 && PrefabCaptureJob.PreflightReusedCount == 3
            && PrefabCaptureJob.ValidCount == 2, "丢弃内存后未复用磁盘缓存或丢失问题结论");

        CaptureInspectionCache saved = PrefabCaptureOutput.LoadInspectionCache(path);
        saved.Version = -1;
        PrefabCaptureOutput.SaveInspectionCache(path, saved);
        ForgetMemoryCache();
        PrefabCaptureJob.Preflight(settings); await WaitIdle();
        Require(PrefabCaptureJob.PreflightCheckedCount == 3 && PrefabCaptureJob.PreflightReusedCount == 0, "版本不匹配仍复用旧缓存");

        saved = PrefabCaptureOutput.LoadInspectionCache(path);
        saved.Environment = "invalid-environment";
        PrefabCaptureOutput.SaveInspectionCache(path, saved);
        ForgetMemoryCache();
        PrefabCaptureJob.Preflight(settings); await WaitIdle();
        Require(PrefabCaptureJob.PreflightCheckedCount == 3, "环境不匹配仍复用旧缓存");

        File.WriteAllText(path, "<broken-cache");
        ForgetMemoryCache();
        PrefabCaptureJob.Preflight(settings); await WaitIdle();
        Require(PrefabCaptureJob.Ready && PrefabCaptureJob.PreflightCheckedCount == 3 && !string.IsNullOrEmpty(PrefabCaptureJob.PreflightCacheWarning)
            && string.IsNullOrEmpty(PrefabCaptureJob.Error), "损坏缓存未安全重建或阻断正常预检");
        saved = PrefabCaptureOutput.LoadInspectionCache(path);
        Require(saved.Entries.Count == 3, "损坏缓存未被有效缓存替换");
        saved.Entries[0].DependencyPaths = null;
        PrefabCaptureOutput.SaveInspectionCache(path, saved);
        ForgetMemoryCache();
        PrefabCaptureJob.Preflight(settings); await WaitIdle();
        Require(PrefabCaptureJob.PreflightCheckedCount == 1 && PrefabCaptureJob.PreflightReusedCount == 2, "无效条目未单独重检");

        saved = PrefabCaptureOutput.LoadInspectionCache(path);
        saved.Entries.Clear();
        PrefabCaptureOutput.SaveInspectionCache(path, saved);
        ForgetMemoryCache();
        Action cancel = () => { if (PrefabCaptureJob.Busy && PrefabCaptureJob.Completed >= 1) PrefabCaptureJob.Cancel(); };
        PrefabCaptureJob.Changed += cancel;
        try { PrefabCaptureJob.Preflight(settings); await WaitIdle(); }
        finally { PrefabCaptureJob.Changed -= cancel; }
        Require(!PrefabCaptureJob.Ready && PrefabCaptureOutput.LoadInspectionCache(path).Entries.Count == 1, "取消时未落盘已完成的检查");
        ForgetMemoryCache();
        PrefabCaptureJob.Preflight(settings); await WaitIdle();
        Require(PrefabCaptureJob.Ready && PrefabCaptureJob.PreflightCheckedCount == 2 && PrefabCaptureJob.PreflightReusedCount == 1,
            "取消后新域没有复用已落盘的部分缓存");
        File.WriteAllText(PersistentSettingsPath, JsonUtility.ToJson(settings));
        Debug.Log("PREFAB_CAPTURE_DISK_CACHE_PASSED: disk reload, version/environment invalidation, corruption, invalid entries, cancellation");
    }

    public static async void VerifyPersistentCacheAfterRestart()
    {
        try
        {
            await CheckPersistentReuse();
            Debug.Log("PREFAB_CAPTURE_RESTART_CACHE_PASSED");
            // 在独立工程中修改无依赖脚本，触发真实程序集重编译和 Domain Reload。
            SessionState.SetBool(ReloadCheckKey, true);
            File.WriteAllText("Assets/Editor/PrefabCaptureReloadMarker.cs", "// " + Guid.NewGuid().ToString("N") + "\r\ninternal static class PrefabCaptureReloadMarker {}\r\n");
            AssetDatabase.ImportAsset("Assets/Editor/PrefabCaptureReloadMarker.cs", ImportAssetOptions.ForceUpdate);
        }
        catch (Exception error) { Debug.LogException(error); EditorApplication.Exit(1); }
    }

    [InitializeOnLoadMethod]
    private static void ContinueAfterCompilation()
    {
        if (!SessionState.GetBool(ReloadCheckKey, false)) return;
        SessionState.SetBool(ReloadCheckKey, false);
        EditorApplication.delayCall += VerifyPersistentCacheAfterCompilation;
    }

    private static async void VerifyPersistentCacheAfterCompilation()
    {
        try
        {
            await CheckPersistentReuse();
            Debug.Log("PREFAB_CAPTURE_RECOMPILE_CACHE_PASSED");
            EditorApplication.Exit(0);
        }
        catch (Exception error) { Debug.LogException(error); EditorApplication.Exit(1); }
    }

    private static async Task CheckPersistentReuse()
    {
        var settings = JsonUtility.FromJson<CaptureSettings>(File.ReadAllText(PersistentSettingsPath));
        PrefabCaptureJob.Preflight(settings); await WaitIdle();
        Require(PrefabCaptureJob.Ready && PrefabCaptureJob.Items.Count == 3 && PrefabCaptureJob.ValidCount == 2
            && PrefabCaptureJob.PreflightCheckedCount == 0 && PrefabCaptureJob.PreflightReusedCount == 3
            && string.IsNullOrEmpty(PrefabCaptureJob.Error) && string.IsNullOrEmpty(PrefabCaptureJob.PreflightCacheWarning),
            "新进程/重编译后未完全复用磁盘缓存：" + PrefabCaptureJob.Message + " " + PrefabCaptureJob.Error + " " + PrefabCaptureJob.PreflightCacheWarning);
    }

    private static async Task ValidateIncrementalPreflight(string output)
    {
        const string folder = "Assets/IncrementalFixtures";
        const string firstPath = folder + "/01_Dependency.prefab";
        const string secondPath = folder + "/02_Unchanged.prefab";
        const string problemPath = folder + "/03_Hidden.prefab";
        const string addedPath = folder + "/04_Added.prefab";
        const string movedPath = folder + "/04_Moved.prefab";
        Directory.CreateDirectory(folder);
        AssetDatabase.Refresh();
        // 仅清理独立验证工程内由本测试创建的新增/移动样本，保证重复运行具有相同起点。
        if (File.Exists(addedPath)) Require(AssetDatabase.DeleteAsset(addedPath), "清理新增测试样本失败");
        if (File.Exists(movedPath)) Require(AssetDatabase.DeleteAsset(movedPath), "清理移动测试样本失败");
        var material = new Material(Shader.Find("UI/Default"));
        AssetDatabase.CreateAsset(material, folder + "/Dependency.mat");
        foreach (string path in new[] { firstPath, secondPath, problemPath })
        {
            var panel = new GameObject("Incremental Panel", typeof(RectTransform));
            AddImage(panel.transform, "Content", Color.red, Vector2.zero, Vector2.one);
            if (path == firstPath) panel.GetComponentInChildren<Image>().material = material;
            if (path == problemPath) panel.transform.GetChild(0).gameObject.SetActive(false);
            PrefabUtility.SaveAsPrefabAsset(panel, path);
            Object.DestroyImmediate(panel);
        }
        AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
        var settings = new CaptureSettings { sourceFolder = folder, workbookPath = Path.Combine(output, "incremental.xlsx") };
        PrefabCaptureJob.Preflight(settings); await WaitIdle();
        Require(PrefabCaptureJob.Ready && PrefabCaptureJob.Items.Count == 3 && PrefabCaptureJob.ValidCount == 2
            && PrefabCaptureJob.PreflightCheckedCount == 3 && PrefabCaptureJob.PreflightReusedCount == 0, "首次预检没有完整检查三个新资产");

        settings.width = 256; settings.background = Color.gray; settings.workbookPath = Path.Combine(output, "incremental-other.xlsx");
        PrefabCaptureJob.Preflight(settings); await WaitIdle();
        Require(PrefabCaptureJob.PreflightCheckedCount == 0 && PrefabCaptureJob.PreflightReusedCount == 3 && PrefabCaptureJob.ValidCount == 2,
            "只修改截图和输出设置时仍重复检查，或缓存丢失问题项");
        Require(PrefabCaptureJob.Items.All(item => item.Row.PngPath.Contains("incremental-other")), "复用检查结论时未重建 PNG 输出路径");

        string oldMaterialHash = AssetDatabase.GetAssetDependencyHash(folder + "/Dependency.mat").ToString();
        material.color = Color.blue;
        EditorUtility.SetDirty(material); AssetDatabase.SaveAssets();
        AssetDatabase.ImportAsset(folder + "/Dependency.mat", ImportAssetOptions.ForceUpdate);
        AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
        PrefabCaptureJob.Preflight(settings); await WaitIdle();
        Require(AssetDatabase.GetAssetDependencyHash(folder + "/Dependency.mat").ToString() != oldMaterialHash, "测试材质内容实际未变化");
        Require(PrefabCaptureJob.PreflightCheckedCount == 1 && PrefabCaptureJob.PreflightReusedCount == 2, "依赖修改未只重检受影响的资产");

        GameObject repaired = PrefabUtility.LoadPrefabContents(problemPath);
        try
        {
            repaired.transform.GetChild(0).gameObject.SetActive(true);
            PrefabUtility.SaveAsPrefabAsset(repaired, problemPath);
        }
        finally { PrefabUtility.UnloadPrefabContents(repaired); }
        PrefabCaptureJob.Preflight(settings); await WaitIdle();
        Require(PrefabCaptureJob.ValidCount == 3 && PrefabCaptureJob.PreflightCheckedCount == 1 && PrefabCaptureJob.PreflightReusedCount == 2,
            "修复问题资产后仍沿用过期错误结论");

        Require(AssetDatabase.CopyAsset(firstPath, addedPath), "新增测试样本失败");
        PrefabCaptureJob.Preflight(settings); await WaitIdle();
        Require(PrefabCaptureJob.Items.Count == 4 && PrefabCaptureJob.PreflightCheckedCount == 1 && PrefabCaptureJob.PreflightReusedCount == 3,
            "目录新增未被发现或导致全部重检");
        Require(AssetDatabase.DeleteAsset(secondPath), "删除独立验证样本失败");
        PrefabCaptureJob.Preflight(settings); await WaitIdle();
        Require(PrefabCaptureJob.Items.Count == 3 && PrefabCaptureJob.PreflightCheckedCount == 0 && PrefabCaptureJob.PreflightReusedCount == 3
            && PrefabCaptureJob.Items.All(item => item.Row.AssetPath != secondPath), "目录删除未被发现或导致全部重检");
        Require(string.IsNullOrEmpty(AssetDatabase.MoveAsset(addedPath, movedPath)), "移动独立验证样本失败");
        PrefabCaptureJob.Preflight(settings); await WaitIdle();
        Require(PrefabCaptureJob.Items.Any(item => item.Row.AssetPath == movedPath && item.Row.Name == "04_Moved")
            && PrefabCaptureJob.Items.All(item => item.Row.AssetPath != addedPath), "移动资产后仍使用旧路径或名称");

        Action cancel = () => { if (PrefabCaptureJob.Busy && PrefabCaptureJob.Completed >= 1) PrefabCaptureJob.Cancel(); };
        PrefabCaptureJob.Changed += cancel;
        try { PrefabCaptureJob.Preflight(settings); await WaitIdle(); }
        finally { PrefabCaptureJob.Changed -= cancel; }
        Require(!PrefabCaptureJob.Ready && PrefabCaptureJob.Items.Count == 1, "快速复用检查时无法取消或错误地标为预检完成");
        PrefabCaptureJob.Preflight(settings); await WaitIdle();
        Require(PrefabCaptureJob.Ready && PrefabCaptureJob.PreflightCheckedCount == 0 && PrefabCaptureJob.PreflightReusedCount == 3,
            "取消后再次预检未复用已有结论");
        Debug.Log("PREFAB_CAPTURE_INCREMENTAL_PASSED: configuration reuse, dependency invalidation, repaired errors, add/delete/move, cancellation");
    }

    private static async Task ValidateInactiveRoots(string output, Canvas targetCanvas)
    {
        Directory.CreateDirectory("Assets/InactiveFixtures");
        AssetDatabase.Refresh();
        const string inactiveCanvasPath = "Assets/InactiveFixtures/01_InactiveCanvas.prefab";
        const string inactivePanelPath = "Assets/InactiveFixtures/03_InactivePanel.prefab";
        var inactiveCanvas = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Fixtures/06_UI.prefab"));
        inactiveCanvas.SetActive(false);
        PrefabUtility.SaveAsPrefabAsset(inactiveCanvas, inactiveCanvasPath);
        Object.DestroyImmediate(inactiveCanvas);
        var hiddenOnly = new GameObject("Hidden Only", typeof(RectTransform));
        hiddenOnly.SetActive(false);
        AddImage(hiddenOnly.transform, "Hidden Image", Color.blue, Vector2.zero, Vector2.one);
        hiddenOnly.transform.GetChild(0).gameObject.SetActive(false);
        PrefabUtility.SaveAsPrefabAsset(hiddenOnly, "Assets/InactiveFixtures/02_HiddenOnly.prefab");
        Object.DestroyImmediate(hiddenOnly);
        if (!File.Exists(inactivePanelPath)) Require(AssetDatabase.CopyAsset("Assets/Fixtures/05_Inactive.prefab", inactivePanelPath), "复制默认关闭的界面失败");
        var sourceBytes = Directory.GetFiles("Assets/InactiveFixtures", "*.prefab").ToDictionary(path => path, File.ReadAllBytes);
        var settings = new CaptureSettings { sourceFolder = "Assets/InactiveFixtures", width = 128, height = 256,
            uiReferenceResolution = new Vector2(128, 256), transparent = true };
        foreach (bool useCanvas in new[] { false, true })
        {
            settings.SetTargetCanvas(useCanvas ? targetCanvas : null);
            settings.workbookPath = Path.Combine(output, useCanvas ? "inactive-canvas.xlsx" : "inactive-default.xlsx");
            PrefabCaptureJob.Preflight(settings); await WaitIdle();
            Require(PrefabCaptureJob.Ready && PrefabCaptureJob.Items.Count == 3 && PrefabCaptureJob.ValidCount == 2,
                "根节点关闭应允许截图，但仅含关闭子节点的界面仍应跳过");
            PrefabCaptureJob.Run(settings, ExistingOutputMode.Resume); await WaitIdle();
            Require(string.IsNullOrEmpty(PrefabCaptureJob.Error), "默认关闭的界面截图失败：" + PrefabCaptureJob.Error);
            CaptureManifest manifest = PrefabCaptureOutput.Load(settings.workbookPath);
            Require(manifest.Rows.Count(row => row.Status == "成功") == 2 && manifest.Rows.Single(row => row.Name == "02_HiddenOnly").Status == "跳过",
                "根节点激活后输出状态不正确");
            Require(sourceBytes.All(pair => pair.Value.SequenceEqual(File.ReadAllBytes(pair.Key))), "截图改写了源 Prefab");
            Require(!AssetDatabase.LoadAssetAtPath<GameObject>(inactiveCanvasPath).activeSelf
                && !AssetDatabase.LoadAssetAtPath<GameObject>(inactivePanelPath).activeSelf, "源 Prefab 根节点被打开");
            Require(CaptureActivationProbe.Activations == 0, "激活临时根节点时激活了业务脚本");
        }
    }

    private static void ValidateSheetGrouping(string output, CaptureManifest captured)
    {
        var grouped = new CaptureManifest
        {
            WorkbookPath = Path.Combine(output, "folder-sheets.xlsx"), Width = 128, Height = 256, ThumbnailSize = 128,
            SourceFolders = new List<string> { "Assets/A/Special", "Assets/B", "Assets/A", "Assets/A" }
        };
        string longFolder = new string('长', 35);
        string[] paths =
        {
            "Assets/A/Root.prefab", "Assets/A/Alpha/Skipped.prefab", "Assets/A/Alpha/Deep/UI.prefab",
            "Assets/B/Alpha/Cube.prefab", "Assets/A/Bad[Name]/Skipped.prefab",
            "Assets/A/" + longFolder + "1/A.prefab", "Assets/A/" + longFolder + "2/B.prefab",
            "Assets/A/Special/Direct.prefab", "Assets/A/Special/Inner/Deep/UI.prefab",
            "Assets/A/alpha/Case.prefab", "Assets/A/History/Skipped.prefab", "Assets/B/中文/Skipped.prefab"
        };
        for (int i = 0; i < paths.Length; ++i)
        {
            bool success = i == 0 || i == 2 || i == 3 || i == 7 || i == 8;
            string source = i == 2 || i == 8 ? "06_UI" : "01_Cube";
            grouped.Rows.Add(new CaptureRow
            {
                Number = i + 1, AssetPath = paths[i], Name = Path.GetFileNameWithoutExtension(paths[i]),
                Status = success ? "成功" : "跳过", Error = success ? "" : "无可渲染内容",
                PngPath = success ? captured.Rows.First(row => row.Name == source && row.Status == "成功").PngPath : null
            });
        }
        PrefabCaptureOutput.WriteWorkbook(grouped);
        // 空批次仍需生成合法工作簿，含问题行但无图片的 Sheet 由独立校验脚本检查。
        PrefabCaptureOutput.WriteWorkbook(new CaptureManifest { WorkbookPath = Path.Combine(output, "empty.xlsx") });
    }

    private static async Task ValidateMultipleFolders(string output)
    {
        Directory.CreateDirectory("Assets/ExtraFixtures");
        AssetDatabase.Refresh();
        const string extraPrefab = "Assets/ExtraFixtures/Extra.prefab";
        if (!File.Exists(extraPrefab)) Require(AssetDatabase.CopyAsset("Assets/Fixtures/01_Cube.prefab", extraPrefab), "复制多目录样本失败");
        var settings = new CaptureSettings
        {
            sourceFolders = new List<string> { "Assets/Fixtures/Nested", "Assets/ExtraFixtures" },
            workbookPath = Path.Combine(output, "multiple-folders.xlsx"), width = 128, height = 256,
            uiReferenceResolution = new Vector2(128, 256), transparent = true
        };
        PrefabCaptureJob.Preflight(settings); await WaitIdle();
        Require(PrefabCaptureJob.Ready && PrefabCaptureJob.Items.Count == 2 && PrefabCaptureJob.ValidCount == 2,
            "多个独立目录没有合并：" + PrefabCaptureJob.Error);
        PrefabCaptureJob.Run(settings, ExistingOutputMode.Resume); await WaitIdle();
        Require(string.IsNullOrEmpty(PrefabCaptureJob.Error), "多目录导出失败：" + PrefabCaptureJob.Error);
        CaptureManifest manifest = PrefabCaptureOutput.Load(settings.workbookPath);
        Require(manifest.Rows.Count == 2 && manifest.Rows.All(row => row.Status == "成功"), "多目录导出行数不正确");
        var timestamps = manifest.Rows.ToDictionary(row => row.PngPath, row => File.GetLastWriteTimeUtc(row.PngPath));

        // 重排目录并重复选择一个目录，仍应复用原输出而不是重截或拒绝续作。
        settings.sourceFolders = new List<string> { "Assets/ExtraFixtures", "Assets/Fixtures/Nested", "Assets/ExtraFixtures" };
        PrefabCaptureJob.Preflight(settings); await WaitIdle();
        PrefabCaptureJob.Run(settings, ExistingOutputMode.Resume); await WaitIdle();
        Require(string.IsNullOrEmpty(PrefabCaptureJob.Error), "目录重排后不能续作：" + PrefabCaptureJob.Error);
        Require(timestamps.All(pair => File.GetLastWriteTimeUtc(pair.Key) == pair.Value), "目录重排后重新截图");

        settings.sourceFolders = new List<string> { "Assets/Fixtures/Nested", "Assets/Fixtures", "Assets/ExtraFixtures", "Assets/Fixtures" };
        PrefabCaptureJob.Preflight(settings); await WaitIdle();
        Require(PrefabCaptureJob.Ready && PrefabCaptureJob.Items.Count == 13 && PrefabCaptureJob.ValidCount == 11,
            "重叠目录重复统计或漏项：" + PrefabCaptureJob.Items.Count);
        string[] paths = PrefabCaptureJob.Items.Select(item => item.Row.AssetPath).ToArray();
        Require(paths.SequenceEqual(paths.OrderBy(path => path, StringComparer.Ordinal)), "多个目录结果未统一排序");
        Require(PrefabCaptureJob.Items.Select(item => item.Row.Guid).Distinct().Count() == 13, "多个目录结果 GUID 未去重");

        var legacy = new CaptureSettings { sourceFolder = "Assets/Fixtures" };
        var migrated = new CaptureSettings { sourceFolders = new List<string> { "Assets/Fixtures" } };
        Require(PrefabCaptureJob.CaptureConfigurationJson(legacy) == PrefabCaptureJob.CaptureConfigurationJson(migrated),
            "旧单目录迁移后改变续作配置身份");

        settings.sourceFolders.Clear();
        PrefabCaptureJob.Preflight(settings); await WaitIdle();
        Require(!PrefabCaptureJob.Ready && !string.IsNullOrEmpty(PrefabCaptureJob.Error), "空列表静默扫描了 Assets");
        settings.sourceFolders.Add("Assets/Fixtures"); settings.sourceFolders.Add("Assets/DoesNotExist");
        PrefabCaptureJob.Preflight(settings); await WaitIdle();
        Require(!PrefabCaptureJob.Ready && PrefabCaptureJob.Error.Contains("第 2 个"), "无效目录未指出位置");
        settings.sourceFolders[1] = "";
        PrefabCaptureJob.Preflight(settings); await WaitIdle();
        Require(!PrefabCaptureJob.Ready && PrefabCaptureJob.Error.Contains("第 2 个"), "未选择的目录未拦截");
    }

    private static async Task ValidateTargetCanvas(string output, Canvas sceneCanvas, Camera sceneCamera)
    {
        Directory.CreateDirectory("Assets/CanvasFixtures");
        AssetDatabase.Refresh();
        foreach (string name in new[] { "01_Cube", "07_OrphanUI", "09_ChildCanvas", "10_AnchoredUI", "11_OwnScaler" })
        {
            string destination = "Assets/CanvasFixtures/" + name + ".prefab";
            if (!File.Exists(destination)) Require(AssetDatabase.CopyAsset("Assets/Fixtures/" + name + ".prefab", destination), "复制 Canvas 验证资产失败");
        }
        var scaler = sceneCanvas.gameObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(256, 512);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;
        var container = new GameObject("Selected Nested Canvas", typeof(RectTransform), typeof(Canvas));
        container.transform.SetParent(sceneCanvas.transform, false);
        var rect = (RectTransform)container.transform;
        rect.anchorMin = Vector2.zero; rect.anchorMax = Vector2.one; rect.offsetMin = rect.offsetMax = Vector2.zero;
        Canvas canvas = container.GetComponent<Canvas>();
        EditorSceneManager.SaveScene(SceneManager.GetActiveScene(), "Assets/Validation.unity");
        string originalScaler = EditorJsonUtility.ToJson(scaler);
        string originalRect = EditorJsonUtility.ToJson(rect);
        var settings = new CaptureSettings { sourceFolder = "Assets/CanvasFixtures", width = 128, height = 256,
            uiReferenceResolution = new Vector2(999, 999), transparent = true };
        settings.SetTargetCanvas(canvas);
        var restored = JsonUtility.FromJson<CaptureSettings>(JsonUtility.ToJson(settings));
        restored.ResolveTargetCanvas();
        Require(restored.targetCanvas == canvas, "保存配置后不能解析场景 Canvas");
        bool observedChild = false;
        EditorApplication.CallbackFunction observe = () =>
        {
            if (canvas != null && canvas.transform.childCount > 0)
            {
                Transform child = canvas.transform.GetChild(0);
                observedChild |= child.GetComponent<Image>() != null && child.gameObject.activeSelf
                    && child.gameObject.hideFlags == HideFlags.HideAndDontSave;
            }
        };
        EditorApplication.update += observe;
        try
        {
            foreach (RenderMode mode in new[] { RenderMode.ScreenSpaceOverlay, RenderMode.ScreenSpaceCamera })
            {
                sceneCanvas.renderMode = mode;
                sceneCanvas.worldCamera = mode == RenderMode.ScreenSpaceCamera ? sceneCamera : null;
                sceneCanvas.planeDistance = 1;
                sceneCanvas.targetDisplay = 1;
                sceneCamera.targetDisplay = 1;
                EditorSceneManager.SaveScene(SceneManager.GetActiveScene(), "Assets/Validation.unity");
                string originalCanvas = EditorJsonUtility.ToJson(sceneCanvas);
                string originalCamera = EditorJsonUtility.ToJson(sceneCamera);
                settings.workbookPath = Path.Combine(output, mode == RenderMode.ScreenSpaceOverlay ? "canvas-overlay.xlsx" : "canvas-camera.xlsx");
                PrefabCaptureJob.Preflight(settings); await WaitIdle();
                Require(PrefabCaptureJob.Ready && PrefabCaptureJob.ValidCount == 5, "指定 Canvas 预检失败：" + PrefabCaptureJob.Error);
                PrefabCaptureJob.Run(settings, ExistingOutputMode.Resume); await WaitIdle();
                Require(string.IsNullOrEmpty(PrefabCaptureJob.Error), "指定 Canvas 截图失败：" + PrefabCaptureJob.Error);
                Require(PrefabCaptureOutput.Load(settings.workbookPath).Rows.All(row => row.Status == "成功"), "指定 Canvas 有截图失败项");
                Require(canvas.transform.childCount == 0, "指定 Canvas 残留截图实例");
                Require(sceneCanvas.enabled && sceneCamera.enabled && canvas.enabled, "原 Canvas 或相机没有恢复");
                Require(EditorJsonUtility.ToJson(sceneCanvas) == originalCanvas && EditorJsonUtility.ToJson(sceneCamera) == originalCamera
                    && EditorJsonUtility.ToJson(scaler) == originalScaler && EditorJsonUtility.ToJson(rect) == originalRect, "指定 Canvas 的原配置发生变化");
                Require(!SceneManager.GetActiveScene().isDirty, "指定 Canvas 截图弄脏场景");
            }
            Require(observedChild, "临时实例没有直接生成在指定 Canvas 下");
            Require(CaptureActivationProbe.Activations == 0, "转移到指定 Canvas 时激活了业务脚本");

            settings.workbookPath = Path.Combine(output, "canvas-cancel.xlsx");
            PrefabCaptureJob.Preflight(settings); await WaitIdle();
            Action cancel = () => { if (PrefabCaptureJob.Completed >= 1) PrefabCaptureJob.Cancel(); };
            PrefabCaptureJob.Changed += cancel;
            PrefabCaptureJob.Run(settings, ExistingOutputMode.Resume); await WaitIdle();
            PrefabCaptureJob.Changed -= cancel;
            Require(canvas.transform.childCount == 0 && !SceneManager.GetActiveScene().isDirty, "取消后未恢复指定 Canvas");
            Require(PrefabCaptureOutput.Load(settings.workbookPath).Rows.Count == 1, "指定 Canvas 取消未保留已完成结果");

            canvas.enabled = false;
            PrefabCaptureJob.Preflight(settings); await WaitIdle();
            Require(!PrefabCaptureJob.Ready && !string.IsNullOrEmpty(PrefabCaptureJob.Error), "接受了禁用 Canvas");
            canvas.enabled = true;
            Object.DestroyImmediate(container);
            PrefabCaptureJob.Preflight(settings); await WaitIdle();
            Require(!PrefabCaptureJob.Ready && !string.IsNullOrEmpty(PrefabCaptureJob.Error), "Canvas 丢失后静默改用临时 Canvas");
        }
        finally { EditorApplication.update -= observe; }
    }

    private static void AddImage(Transform parent, string name, Color color, Vector2 min, Vector2 max)
    {
        var item = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        item.transform.SetParent(parent, false);
        var rect = (RectTransform)item.transform;
        rect.anchorMin = min; rect.anchorMax = max; rect.offsetMin = rect.offsetMax = Vector2.zero;
        item.GetComponent<Image>().color = color;
    }

    private static async Task WaitIdle()
    {
        double deadline = EditorApplication.timeSinceStartup + 120;
        while (PrefabCaptureJob.Busy)
        {
            if (EditorApplication.timeSinceStartup > deadline) throw new TimeoutException(PrefabCaptureJob.Message);
            await Task.Delay(30);
        }
    }

    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
}

