using System;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace UIR.EditorTools.PrefabCapture
{
    // Canvas 的原生批处理需要跨帧，必须让 GameView 真正使用固定分辨率，而不只改一次 RT 尺寸。
    internal sealed class PrefabCaptureGameView : IDisposable
    {
        private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private EditorWindow window;
        private object group;
        private object temporarySize;
        private PropertyInfo selectedIndex;
        private int originalIndex;
        private bool createdWindow;
        private EditorWindow originalFocus;

        public PrefabCaptureGameView(int width, int height)
        {
            try
            {
                Assembly assembly = typeof(EditorWindow).Assembly;
                Type viewType = assembly.GetType("UnityEditor.GameView", true);
                originalFocus = EditorWindow.focusedWindow;
                var existing = Resources.FindObjectsOfTypeAll(viewType);
                createdWindow = existing.Length == 0;
                window = createdWindow ? EditorWindow.GetWindow(viewType, false, "Game", false) : (EditorWindow)existing[0];
                selectedIndex = viewType.GetProperty("selectedSizeIndex", Flags);
                if (selectedIndex == null) throw new NotSupportedException("GameView 分辨率接口不可用。");
                originalIndex = (int)selectedIndex.GetValue(window);
                Type sizesType = assembly.GetType("UnityEditor.GameViewSizes", true);
                object sizes = sizesType.BaseType.GetProperty("instance", BindingFlags.Static | BindingFlags.Public).GetValue(null);
                object groupType = sizesType.GetProperty("currentGroupType", Flags).GetValue(sizes);
                group = sizesType.GetMethod("GetGroup", Flags).Invoke(sizes, new[] { groupType });
                Type sizeType = assembly.GetType("UnityEditor.GameViewSize", true);
                Type sizeKind = assembly.GetType("UnityEditor.GameViewSizeType", true);
                temporarySize = Activator.CreateInstance(sizeType, Flags, null,
                    new[] { Enum.Parse(sizeKind, "FixedResolution"), (object)width, height, "UIR 临时截图 " + Guid.NewGuid().ToString("N") }, null);
                group.GetType().GetMethod("AddCustomSize", Flags).Invoke(group, new[] { temporarySize });
                int count = (int)group.GetType().GetMethod("GetTotalCount", Flags).Invoke(group, null);
                selectedIndex.SetValue(window, count - 1);
                window.Repaint();
                if (originalFocus != null) originalFocus.Focus();
            }
            catch { Dispose(); throw; }
        }

        public void Dispose()
        {
            try
            {
                if (window != null && selectedIndex != null) selectedIndex.SetValue(window, originalIndex);
                if (group != null && temporarySize != null)
                {
                    Type type = group.GetType();
                    int count = (int)type.GetMethod("GetTotalCount", Flags).Invoke(group, null);
                    // 按对象身份移除，只清理本次创建的尺寸，保留用户新增的其他尺寸。
                    for (int i = 0; i < count; ++i)
                        if (ReferenceEquals(type.GetMethod("GetGameViewSize", Flags).Invoke(group, new object[] { i }), temporarySize))
                        { type.GetMethod("RemoveCustomSize", Flags).Invoke(group, new object[] { i }); break; }
                }
            }
            finally
            {
                temporarySize = null; group = null;
                if (window != null) { window.Repaint(); if (createdWindow) window.Close(); }
                window = null;
                if (originalFocus != null) originalFocus.Focus();
            }
        }
    }
}
