using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace UIR.EditorTools.PrefabCapture
{
    internal sealed class PrefabCaptureRenderer : IDisposable
    {
        private readonly CaptureSettings settings;
        private GameObject root;
        private Camera camera;
        private Light light;
        private GameObject instance;
        private GameObject uiWrapper;
        private RenderIsolation preparation;
        private PrefabCaptureGameView gameView;
        private readonly Scene scene;
        private readonly Scene activeScene;
        private readonly Canvas targetCanvas;
        private readonly Canvas contextCanvas;
        private readonly Camera contextCamera;

        public PrefabCaptureRenderer(CaptureSettings settings)
        {
            this.settings = settings;
            activeScene = SceneManager.GetActiveScene();
            targetCanvas = settings.targetCanvas;
            contextCanvas = targetCanvas != null ? targetCanvas.rootCanvas : null;
            contextCamera = contextCanvas != null && contextCanvas.renderMode != RenderMode.ScreenSpaceOverlay ? contextCanvas.worldCamera : null;
            scene = targetCanvas != null ? targetCanvas.gameObject.scene : activeScene;
            if (!scene.IsValid() || !scene.isLoaded) throw new InvalidOperationException("请先打开普通场景。");
            try
            {
                root = new GameObject("__UIR_PrefabBatchCapture") { hideFlags = HideFlags.HideAndDontSave };
                root.SetActive(false);
                SceneManager.MoveGameObjectToScene(root, scene);
                camera = NewChild("Capture Camera").AddComponent<Camera>();
                // Camera 模式沿用指定 Canvas 的实际相机，避免临时相机重复清屏。
                camera.enabled = contextCamera == null;
                camera.transform.localPosition = settings.cameraPosition;
                camera.transform.localEulerAngles = settings.cameraRotation;
                camera.orthographic = settings.orthographic;
                camera.orthographicSize = settings.orthographicSize;
                camera.fieldOfView = settings.fieldOfView;
                camera.nearClipPlane = settings.nearClip;
                camera.farClipPlane = settings.farClip;
                camera.clearFlags = CameraClearFlags.SolidColor;
                Color color = settings.background; color.a = settings.transparent ? 0 : 1;
                camera.backgroundColor = color;
                camera.allowHDR = false;
                camera.allowMSAA = false;
                camera.useOcclusionCulling = false;
                camera.targetDisplay = 0;
                light = NewChild("Capture Light").AddComponent<Light>();
                light.type = LightType.Directional;
                light.transform.localEulerAngles = settings.lightRotation;
                light.color = settings.lightColor;
                light.intensity = settings.lightIntensity;
                gameView = new PrefabCaptureGameView(settings.width, settings.height);
            }
            catch { Dispose(); throw; }
        }

        private GameObject NewChild(string name)
        {
            var child = new GameObject(name) { hideFlags = HideFlags.HideAndDontSave };
            child.transform.SetParent(root.transform, false);
            return child;
        }

        public void Load(GameObject prefab)
        {
            if (!scene.isLoaded || SceneManager.GetActiveScene() != activeScene)
                throw new InvalidOperationException("活动场景发生变化，请重新预检。");
            ValidateTargetCanvas();
            // 在非激活父节点下复制并停用驱动，再激活；不修改 Prefab 资产。
            EndPreparation();
            if (instance != null) Object.DestroyImmediate(instance);
            if (uiWrapper != null) Object.DestroyImmediate(uiWrapper);
            instance = Object.Instantiate(prefab, root.transform, false);
            instance.name = prefab.name;
            // UI 的 anchoredPosition 属于布局数据，不能像模型一样把根位置强制归零。
            if (!(instance.transform is RectTransform)) instance.transform.localPosition = Vector3.zero;
            foreach (Transform item in instance.GetComponentsInChildren<Transform>(true))
            {
                item.gameObject.hideFlags = HideFlags.HideAndDontSave;
                GameObjectUtility.SetStaticEditorFlags(item.gameObject, 0);
            }
            foreach (Behaviour behaviour in instance.GetComponentsInChildren<Behaviour>(true))
            {
                if (behaviour == null) continue;
                // 保留 UI 绘制和布局组件，禁用业务脚本、动画、Timeline、视频、音频及自带相机/灯光。
                Type type = behaviour.GetType();
                string ns = type.Namespace ?? "";
                bool visual = behaviour is Canvas || ns == "UnityEngine.UI" || ns == "TMPro";
                if (!visual) behaviour.enabled = false;
            }
            foreach (ParticleSystem particle in instance.GetComponentsInChildren<ParticleSystem>(true))
            {
                var main = particle.main; main.playOnAwake = false;
                particle.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                var renderer = particle.GetComponent<ParticleSystemRenderer>();
                if (renderer != null) renderer.enabled = false;
            }
            foreach (TrailRenderer trail in instance.GetComponentsInChildren<TrailRenderer>(true)) trail.enabled = false;
            foreach (Rigidbody body in instance.GetComponentsInChildren<Rigidbody>(true)) body.isKinematic = true;
            foreach (Rigidbody2D body in instance.GetComponentsInChildren<Rigidbody2D>(true)) body.simulated = false;
            if (targetCanvas != null)
            {
                // 先保持实例关闭再转移到真实 Canvas，防止重挂父节点时触发业务驱动。
                instance.SetActive(false);
                instance.transform.SetParent(targetCanvas.transform, false);
                RestoreRootLayout(prefab);
                Canvas sourceCanvas = prefab.GetComponent<Canvas>();
                if (sourceCanvas != null && sourceCanvas.renderMode != RenderMode.WorldSpace && instance.transform is RectTransform canvasRect)
                {
                    // 原屏幕 Canvas 的根变换由屏幕驱动（序列化缩放甚至可能为 0）；作为子 Canvas 时改为铺满容器。
                    canvasRect.anchorMin = Vector2.zero; canvasRect.anchorMax = Vector2.one;
                    canvasRect.pivot = Vector2.one * 0.5f; canvasRect.sizeDelta = Vector2.zero;
                    canvasRect.anchoredPosition3D = Vector3.zero;
                    canvasRect.localScale = Vector3.one; canvasRect.localRotation = Quaternion.identity;
                }
            }
            else if (instance.transform is RectTransform rect && instance.GetComponent<Canvas>() == null)
            {
                // 子 Canvas 通常仅负责排序，不能替代界面根节点所依赖的布局容器。
                var canvasObject = new GameObject("Static UI Canvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler)) { hideFlags = HideFlags.HideAndDontSave };
                uiWrapper = canvasObject;
                canvasObject.transform.SetParent(root.transform, false);
                canvasObject.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
                var scaler = canvasObject.GetComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = settings.uiReferenceResolution;
                scaler.screenMatchMode = settings.uiScreenMatchMode;
                scaler.matchWidthOrHeight = settings.uiMatchWidthOrHeight;
                rect.SetParent(canvasObject.transform, false);
                // 临时 Transform 父节点可能影响 RectTransform 换算，从资产恢复序列化的锚点布局。
                RestoreRootLayout(prefab);
            }
            foreach (Canvas canvas in root.GetComponentsInChildren<Canvas>(true))
            {
                canvas.targetDisplay = 0;
                if (canvas.renderMode == RenderMode.ScreenSpaceCamera)
                {
                    canvas.worldCamera = camera;
                    canvas.planeDistance = Mathf.Clamp(10, settings.nearClip + 0.01f, settings.farClip - 0.01f);
                }
            }
            // Canvas 原生批处理在 PlayerLoop 更新，需先隔离并激活，再等待后续帧重绘。
            // 环境光只在同步截图时调整，避免跨帧改动 RenderSettings。
            preparation = new RenderIsolation(root, settings, contextCanvas, contextCamera, false);
            root.SetActive(true);
            // 默认关闭的界面也需截图；仅激活临时根节点，不递归打开隐藏的子节点。
            instance.SetActive(true);
            Canvas.ForceUpdateCanvases();
            EditorApplication.QueuePlayerLoopUpdate();
        }

        public Task<byte[]> CapturePixels()
        {
            ValidateTargetCanvas();
            if (Event.current == null || Event.current.type != EventType.Repaint)
                throw new InvalidOperationException("GameView 截图必须在编辑器窗口的 Repaint 回调中执行。");
            if (!SystemInfo.supportsAsyncGPUReadback) throw new NotSupportedException("当前图形设备不支持异步 GPU 回读。");
            if (instance == null) throw new InvalidOperationException("尚未加载预制体。");
            Type gameViewType = typeof(EditorWindow).Assembly.GetType("UnityEditor.GameView", true);
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            Type baseType = gameViewType.BaseType;
            var size = baseType.GetProperty("targetSize", flags);
            var display = baseType.GetProperty("targetDisplay", flags);
            var gizmos = baseType.GetProperty("showGizmos", flags);
            var renderGui = baseType.GetProperty("renderIMGUI", flags);
            var render = baseType.GetMethod("RenderView", flags, null, new[] { typeof(Vector2), typeof(bool) }, null);
            if (size == null || display == null || gizmos == null || renderGui == null || render == null)
                throw new NotSupportedException("当前 Unity 的 GameView 接口不兼容，已停止本项截图。");
            EditorWindow previousFocus = EditorWindow.focusedWindow;
            var existingViews = Resources.FindObjectsOfTypeAll(gameViewType);
            EditorWindow view = existingViews.Length > 0 ? (EditorWindow)existingViews[0] : EditorWindow.GetWindow(gameViewType, false, "Game", false);
            bool createdView = existingViews.Length == 0;
            object oldSize = size.GetValue(view), oldDisplay = display.GetValue(view), oldGizmos = gizmos.GetValue(view);
            object oldRenderGui = renderGui.GetValue(view);
            RenderTexture owned = null;
            try
            {
                using (new RenderIsolation(root, settings, contextCanvas, contextCamera))
                {
                    size.SetValue(view, new Vector2(settings.width, settings.height));
                    display.SetValue(view, 0);
                    gizmos.SetValue(view, false);
                    renderGui.SetValue(view, true);
                    root.SetActive(true);
                    Canvas.ForceUpdateCanvases();
                    var rendered = render.Invoke(view, new object[] { Vector2.zero, true }) as RenderTexture;
                    if (rendered == null || rendered.width != settings.width || rendered.height != settings.height)
                        throw new InvalidOperationException("Game 视图未生成指定尺寸的画面。");
                    owned = new RenderTexture(settings.width, settings.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
                        { hideFlags = HideFlags.HideAndDontSave };
                    owned.Create();
                    Graphics.Blit(rendered, owned);
                }
                var completion = new TaskCompletionSource<byte[]>();
                RenderTexture pending = owned;
                AsyncGPUReadback.Request(pending, 0, TextureFormat.RGBA32, request =>
                {
                    try
                    {
                        if (request.hasError) completion.TrySetException(new InvalidOperationException("GPU 回读失败。"));
                        else completion.TrySetResult(request.GetData<byte>().ToArray());
                    }
                    catch (Exception error) { completion.TrySetException(error); }
                    finally { pending.Release(); Object.DestroyImmediate(pending); }
                });
                owned = null;
                return completion.Task;
            }
            finally
            {
                EndPreparation();
                size.SetValue(view, oldSize); display.SetValue(view, oldDisplay); gizmos.SetValue(view, oldGizmos);
                renderGui.SetValue(view, oldRenderGui);
                view.Repaint();
                if (createdView) view.Close();
                if (previousFocus != null) previousFocus.Focus();
                if (owned != null) { owned.Release(); Object.DestroyImmediate(owned); }
            }
        }

        public void Dispose()
        {
            try { EndPreparation(); }
            finally
            {
                try
                {
                    // 指定 Canvas 时实例不属于临时根节点，必须单独释放。
                    if (instance != null) Object.DestroyImmediate(instance);
                    if (root != null) Object.DestroyImmediate(root);
                }
                finally
                {
                    root = null; instance = null;
                    gameView?.Dispose(); gameView = null;
                }
            }
        }

        public void EndPreparation()
        {
            try
            {
                if (instance != null) instance.SetActive(false);
                if (root != null) root.SetActive(false);
            }
            finally { preparation?.Dispose(); preparation = null; }
        }

        private void RestoreRootLayout(GameObject prefab)
        {
            if (!(instance.transform is RectTransform rect) || !(prefab.transform is RectTransform source)) return;
            rect.anchorMin = source.anchorMin; rect.anchorMax = source.anchorMax;
            rect.pivot = source.pivot; rect.sizeDelta = source.sizeDelta;
            rect.anchoredPosition3D = source.anchoredPosition3D;
            rect.localScale = source.localScale; rect.localRotation = source.localRotation;
        }

        private void ValidateTargetCanvas()
        {
            if (string.IsNullOrEmpty(settings.targetCanvasId) && targetCanvas == null) return;
            if (targetCanvas == null || contextCanvas == null || !targetCanvas.gameObject.activeInHierarchy
                || !targetCanvas.enabled || !contextCanvas.enabled || targetCanvas.rootCanvas != contextCanvas
                || targetCanvas.gameObject.scene != scene)
                throw new InvalidOperationException("指定 Canvas 已删除、关闭或更换层级，请重新预检。");
            if (contextCanvas.renderMode != RenderMode.ScreenSpaceOverlay && contextCanvas.worldCamera != contextCamera)
                throw new InvalidOperationException("指定 Canvas 的相机已变化，请重新预检。");
        }

        // 场景组件在 Canvas 准备期间暂时屏蔽；环境光仅在同步 RenderView 中调整，逆序恢复。
        private sealed class RenderIsolation : IDisposable
        {
            private readonly List<Action> restore = new List<Action>();
            public RenderIsolation(GameObject root, CaptureSettings settings, Canvas contextCanvas, Camera contextCamera, bool environment = true)
            {
                try
                {
                    // 截图固定采集 Display 1；已有 Canvas/相机的目标显示器在本项结束后恢复。
                    if (contextCanvas != null)
                    {
                        int display = contextCanvas.targetDisplay;
                        restore.Add(() => { if (contextCanvas) contextCanvas.targetDisplay = display; });
                        contextCanvas.targetDisplay = 0;
                    }
                    if (contextCamera != null)
                    {
                        int display = contextCamera.targetDisplay;
                        restore.Add(() => { if (contextCamera) contextCamera.targetDisplay = display; });
                        contextCamera.targetDisplay = 0;
                    }
                    foreach (Camera item in SceneObjects<Camera>(root))
                    {
                        if (item == contextCamera) continue;
                        bool value = item.enabled; restore.Add(() => { if (item) item.enabled = value; }); item.enabled = false;
                    }
                    foreach (Canvas item in SceneObjects<Canvas>(root))
                    {
                        if (InCanvasContext(item, contextCanvas)) continue;
                        bool value = item.enabled; restore.Add(() => { if (item) item.enabled = value; }); item.enabled = false;
                    }
                    foreach (Light item in SceneObjects<Light>(root))
                    { int value = item.cullingMask; restore.Add(() => { if (item) item.cullingMask = value; }); item.cullingMask = 0; }
                    foreach (Renderer item in SceneObjects<Renderer>(root))
                    {
                        if (InCanvasContext(item, contextCanvas)) continue;
                        bool value = item.forceRenderingOff; restore.Add(() => { if (item) item.forceRenderingOff = value; }); item.forceRenderingOff = true;
                    }
                    foreach (Terrain item in SceneObjects<Terrain>(root))
                    { bool value = item.enabled; restore.Add(() => { if (item) item.enabled = value; }); item.enabled = false; }
                    if (environment)
                    {
                        AmbientMode mode = RenderSettings.ambientMode; Color ambient = RenderSettings.ambientLight; bool fog = RenderSettings.fog;
                        restore.Add(() => { RenderSettings.ambientMode = mode; RenderSettings.ambientLight = ambient; RenderSettings.fog = fog; });
                        RenderSettings.ambientMode = AmbientMode.Flat; RenderSettings.ambientLight = settings.ambientColor; RenderSettings.fog = false;
                    }
                }
                catch { Dispose(); throw; }
            }

            private static bool InCanvasContext(Component item, Canvas canvas)
            { return canvas != null && item.transform.IsChildOf(canvas.transform); }

            private static IEnumerable<T> SceneObjects<T>(GameObject root) where T : Component
            {
                return Resources.FindObjectsOfTypeAll<T>().Where(item => item.gameObject.scene.IsValid()
                    && item.gameObject.scene.isLoaded && !EditorUtility.IsPersistent(item)
                    && !item.transform.IsChildOf(root.transform));
            }

            public void Dispose()
            {
                for (int i = restore.Count - 1; i >= 0; --i)
                {
                    try { restore[i](); }
                    catch (Exception error) { Debug.LogException(error); }
                }
                restore.Clear();
            }
        }

    }
}
