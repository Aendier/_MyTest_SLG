using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace UIR.EditorTools.PrefabCapture
{
    [Serializable]
    internal sealed class CaptureSettings
    {
        public string sourceFolder = "Assets";
        // null 表示沿用旧单目录配置；空列表表示用户尚未选择任何扫描目录。
        public List<string> sourceFolders;
        public string workbookPath = "";
        public string pngFolderName = "";
        public bool openExcelWhenFinished;
        public string targetCanvasId = "";
        // 场景引用通过 GlobalObjectId 保存，避免重启编辑器后误用已复用的 InstanceID。
        [NonSerialized] public Canvas targetCanvas;
        public int width = 750;
        public int height = 1334;
        // 无根 Canvas 的界面沿用 Start 场景的设计尺寸；图片分辨率可独立调整。
        public Vector2 uiReferenceResolution = new Vector2(750, 1334);
        public CanvasScaler.ScreenMatchMode uiScreenMatchMode = CanvasScaler.ScreenMatchMode.Expand;
        public float uiMatchWidthOrHeight;
        public Color background = new Color(0.18f, 0.18f, 0.18f, 1f);
        public bool transparent;
        public Vector3 cameraPosition = new Vector3(0, 0, -10);
        public Vector3 cameraRotation = Vector3.zero;
        public bool orthographic = true;
        public float orthographicSize = 5;
        public float fieldOfView = 40;
        public float nearClip = 0.01f;
        public float farClip = 2000;
        public Vector3 lightRotation = new Vector3(40, -30, 0);
        public Color lightColor = Color.white;
        public float lightIntensity = 1;
        public Color ambientColor = new Color(0.5f, 0.5f, 0.5f, 1);
        public bool flipVertically = true;
        public int thumbnailSize = 128;

        public IEnumerable<string> GetSourceFolders()
        { return sourceFolders ?? (IEnumerable<string>)new[] { sourceFolder }; }

        public void SetTargetCanvas(Canvas canvas)
        {
            targetCanvas = canvas;
            targetCanvasId = canvas == null ? "" : GlobalObjectId.GetGlobalObjectIdSlow(canvas).ToString();
            // 未保存场景没有稳定的全局身份，只在本次编辑器会话内保留引用。
            if (canvas != null && string.IsNullOrEmpty(canvas.gameObject.scene.path))
            {
                const string sessionKey = "UIR.PrefabCapture.CanvasSession";
                string session = SessionState.GetString(sessionKey, "");
                if (string.IsNullOrEmpty(session)) { session = Guid.NewGuid().ToString("N"); SessionState.SetString(sessionKey, session); }
                targetCanvasId = "UnsavedScene:" + session + ":" + canvas.GetInstanceID();
            }
        }

        public void ResolveTargetCanvas()
        {
            if (targetCanvas == null && GlobalObjectId.TryParse(targetCanvasId, out GlobalObjectId id))
                targetCanvas = GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) as Canvas;
        }
    }

    // 纯数据对象可跨线程传递；后台不持有任何 UnityEngine.Object。
    [Serializable]
    public sealed class CaptureRow
    {
        public int Number;
        public string Guid;
        public string Name;
        public string AssetPath;
        public string DependencyHash;
        public string PngPath;
        public string Status;
        public string Error;
        public long PngBytes;
    }

    [Serializable]
    public sealed class CaptureManifest
    {
        public int Version = 1;
        public string Signature;
        public string WorkbookPath;
        public string PngDirectory;
        public int Width;
        public int Height;
        public int ThumbnailSize;
        public double AverageSeconds;
        // 保存扫描根目录供后台按第一层子目录分 Sheet；旧清单续作时由当前配置补齐。
        public List<string> SourceFolders = new List<string>();
        public List<CaptureRow> Rows = new List<CaptureRow>();
    }

    // 预检持久缓存只保存纯数据，不能携带 Unity 对象或把加载异常写成稳定结论。
    [Serializable]
    public sealed class CaptureInspectionResult
    {
        public string Guid;
        public string DependencyHash;
        public string Problem;
        public string[] DependencyPaths;
        public string[] DependencyHashes;
    }

    [Serializable]
    public sealed class CaptureInspectionCache
    {
        public int Version;
        public string ProjectPath;
        public string Environment;
        public List<CaptureInspectionResult> Entries = new List<CaptureInspectionResult>();
    }

    internal enum ExistingOutputMode { Resume, Overwrite, SaveAs }

    internal sealed class PreflightItem
    {
        public CaptureRow Row;
        public string Problem;
    }
}
