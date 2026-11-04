using System;
using System.Collections.Generic;
using System.Text;
using Sirenix.OdinInspector;
using Sirenix.OdinInspector.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.U2D;

namespace UIR.EditorTools
{
    public sealed class TextureCompressionWindow : OdinEditorWindow
    {
        // 临时副本保持隐藏且不落盘，但不能携带 HideAndDontSave 内含的 NotEditable 标志。
        private const HideFlags EditingCopyFlags = HideFlags.HideAndDontSave & ~HideFlags.NotEditable;

        [ShowInInspector, InlineEditor(InlineEditorObjectFieldModes.Hidden), PropertyOrder(-1)]
        [LabelText("压缩格式规则（保存后手动应用）")]
        [InfoBox("每套规则可关联多个包含目录和排除目录。只修改选定平台的压缩格式；保留尺寸、编码质量、Mipmap、Read/Write 和 Sprite 数据。保存配置不会自动修改图片。应用期间暂时暂停统一导入工具的自动预设，完成后恢复原开关。")]
        // InlineEditor 会继承承载属性的只读状态，需要 setter 才能编辑内部规则。
        private TextureCompressionConfig Config
        {
            get => _editingConfig;
            set => _editingConfig = value;
        }

        [ShowInInspector, ReadOnly, MultiLineProperty(6), PropertyOrder(4)]
        [LabelText("预览与处理结果")]
        private string _result = "尚未预览。";

        [SerializeField, HideInInspector] private TextureCompressionConfig _editingConfig;
        [SerializeField, HideInInspector] private string _savedSnapshot;
        [NonSerialized] private TextureCompressionConfig _savedConfig;
        private bool _externalChanges;

        /// <summary>菜单统一在 UIRMenuRegister 中注册，避免出现两套压缩规则入口。</summary>
        public static void Open()
        {
            var window = GetWindow<TextureCompressionWindow>("贴图压缩格式设置");
            window.minSize = new Vector2(560, 440);
            window.Show();
        }

        protected override void OnEnable()
        {
            base.OnEnable();
            _savedConfig = TextureCompressionConfig.LoadOrCreate();
            if (_editingConfig == null)
                ReloadConfig();
            _editingConfig.hideFlags = EditingCopyFlags;
            saveChangesMessage = "压缩规则有未保存修改，是否保存？保存不会应用到图片。";
            RefreshState();
        }

        protected override void OnDestroy()
        {
            base.OnDestroy();
            if (_editingConfig != null && !EditorUtility.IsPersistent(_editingConfig))
                DestroyImmediate(_editingConfig);
            _editingConfig = null;
        }

        private void OnInspectorUpdate()
        {
            RefreshState();
        }

        private void RefreshState()
        {
            if (_savedConfig == null || _editingConfig == null)
                return;
            // 只比较配置字段，忽略编辑副本的 HideFlags 等 Unity 对象状态。
            string editing = JsonUtility.ToJson(_editingConfig);
            string saved = JsonUtility.ToJson(_savedConfig);
            bool editingChanged = editing != _savedSnapshot;
            _externalChanges = saved != _savedSnapshot;
            if (_externalChanges && (!editingChanged || editing == saved))
            {
                ReloadConfig();
                return;
            }
            if (hasUnsavedChanges != editingChanged)
            {
                hasUnsavedChanges = editingChanged;
                _result = "配置已变化，请保存后重新预览。";
                Repaint();
            }
        }

        private void ReloadConfig()
        {
            if (_editingConfig == null)
            {
                _editingConfig = Instantiate(_savedConfig);
                _editingConfig.hideFlags = EditingCopyFlags;
            }
            else
            {
                EditorUtility.CopySerializedManagedFieldsOnly(_savedConfig, _editingConfig);
            }
            _savedSnapshot = JsonUtility.ToJson(_savedConfig);
            _externalChanges = false;
            hasUnsavedChanges = false;
            _result = "已加载保存的配置，请预览匹配结果。";
            Repaint();
        }

        [Button("保存配置", ButtonSizes.Large), PropertyOrder(0)]
        private void SaveConfig()
        {
            SaveChanges();
        }

        public override void SaveChanges()
        {
            RefreshState();
            if (_savedConfig == null || _editingConfig == null)
                return;
            if (_externalChanges)
            {
                int choice = EditorUtility.DisplayDialogComplex("压缩配置已被外部修改",
                    "当前保存的配置和窗口中的配置均有变化。请选择保留哪一份。", "覆盖保存", "取消", "重新加载");
                if (choice == 1)
                    return;
                if (choice == 2)
                {
                    ReloadConfig();
                    base.DiscardChanges();
                    return;
                }
            }
            EditorUtility.CopySerializedManagedFieldsOnly(_editingConfig, _savedConfig);
            EditorUtility.SetDirty(_savedConfig);
            AssetDatabase.SaveAssetIfDirty(_savedConfig);
            _savedSnapshot = JsonUtility.ToJson(_savedConfig);
            _externalChanges = false;
            base.SaveChanges();
            _result = "配置已保存，尚未应用。";
        }

        public override void DiscardChanges()
        {
            if (_savedConfig != null)
                ReloadConfig();
            base.DiscardChanges();
        }

        private bool CanUseSavedConfig()
        {
            RefreshState();
            if (_savedConfig == null)
                return false;
            if (hasUnsavedChanges)
            {
                EditorUtility.DisplayDialog("配置尚未保存", "请先保存配置，再预览或应用。", "确定");
                return false;
            }
            return !EditorApplication.isCompiling && !EditorApplication.isPlayingOrWillChangePlaymode;
        }

        [Button("预览匹配结果", ButtonSizes.Large), PropertyOrder(1)]
        private void PreviewRules()
        {
            if (CanUseSavedConfig())
                _result = BuildSummary(_savedConfig, _savedConfig.FindCandidateAssetPaths());
        }

        private static string BuildSummary(TextureCompressionConfig config, List<string> paths)
        {
            var textures = new Dictionary<TextureCompressionRule, int>();
            var atlases = new Dictionary<TextureCompressionRule, int>();
            var conflicts = new List<string>();
            foreach (string path in paths)
            {
                List<TextureCompressionRule> matchingRules = config.FindMatchingRules(path);
                if (matchingRules.Count == 0)
                    continue;
                if (matchingRules.Count > 1)
                {
                    string ruleNames = string.Join("、", matchingRules.ConvertAll(rule => rule.RuleName).ToArray());
                    conflicts.Add(path + "（" + ruleNames + "）");
                    continue;
                }

                TextureCompressionRule rule = matchingRules[0];
                var counts = AssetImporter.GetAtPath(path) is TextureImporter ? textures : atlases;
                counts.TryGetValue(rule, out int count);
                counts[rule] = count + 1;
            }
            var text = new StringBuilder($"共匹配 {paths.Count} 个资源，只修改压缩格式。\n");
            if (conflicts.Count > 0)
            {
                text.AppendLine($"规则冲突：{conflicts.Count} 个资源，必须调整规则后才能应用。\n");
                int maxConflictLines = Math.Min(conflicts.Count, 12);
                for (int index = 0; index < maxConflictLines; index++)
                    text.AppendLine("  冲突：" + conflicts[index]);
                if (conflicts.Count > maxConflictLines)
                    text.AppendLine($"  ……其余 {conflicts.Count - maxConflictLines} 个冲突未展开");
            }
            if (config.Rules != null)
            {
                foreach (TextureCompressionRule rule in config.Rules)
                {
                    if (rule == null || !rule.Enabled)
                        continue;
                    textures.TryGetValue(rule, out int textureCount);
                    atlases.TryGetValue(rule, out int atlasCount);
                    int includeCount = rule.Folders?.Count ?? 0;
                    int excludeCount = rule.ExcludedFolders?.Count ?? 0;
                    text.AppendLine($"{rule.RuleName}：图片 {textureCount}，图集 {atlasCount}；包含目录 {includeCount}，排除目录 {excludeCount}；{rule.Platform} / {rule.Format}");
                }
            }
            return text.ToString();
        }

        [Button("应用压缩格式", ButtonSizes.Large), PropertyOrder(2)]
        private void ApplyRules()
        {
            if (!CanUseSavedConfig())
                return;
            List<string> paths = _savedConfig.FindCandidateAssetPaths();
            _result = BuildSummary(_savedConfig, paths);
            List<string> conflicts = _savedConfig.FindConflictingAssetPaths(paths);
            if (conflicts.Count > 0)
            {
                _result += "\n请调整包含目录、排除目录或规则范围后重新预览。";
                EditorUtility.DisplayDialog("存在规则冲突", _result, "确定");
                return;
            }
            if (paths.Count == 0 || !EditorUtility.DisplayDialog("应用压缩格式", _result, "应用", "取消"))
                return;

            _result = ApplyRules(_savedConfig, paths, true);
            Debug.Log($"[TextureCompression] {_result}");
            EditorUtility.DisplayDialog("压缩格式处理结果", _result, "确定");
        }

        internal static string ApplyRules(TextureCompressionConfig config, List<string> paths, bool showProgress)
        {
            List<string> conflicts = config?.FindConflictingAssetPaths(paths);
            if (conflicts != null && conflicts.Count > 0)
                return $"检测到 {conflicts.Count} 个规则冲突，未应用任何资源。";

            int changed = 0;
            int unchanged = 0;
            int failed = 0;
            int processed = 0;
            bool editingAssets = false;
            // SaveAndReimport 仍会执行已有的自动预设；仅在本次导入期间暂停，避免连带修改其他属性。
            var importConfig = AssetDatabase.LoadAssetAtPath<ImageImportSettingsConfig>(ImageImportSettingsConfig.AssetPath);
            bool restoreAutoImport = importConfig != null && importConfig.Enabled;
            try
            {
                if (restoreAutoImport)
                    importConfig.Enabled = false;
                AssetDatabase.StartAssetEditing();
                editingAssets = true;
                foreach (string path in paths)
                {
                    // 取消保留已完成的设置，在结果中列出尚未处理的数量。
                    if (showProgress && EditorUtility.DisplayCancelableProgressBar("应用压缩格式", path, (float)processed / paths.Count))
                        break;
                    processed++;
                    try
                    {
                        TextureCompressionRule rule = config.FindRule(path);
                        bool assetChanged;
                        var importer = AssetImporter.GetAtPath(path) as TextureImporter;
                        if (importer != null)
                        {
                            assetChanged = TextureCompressionConfig.ApplyToTexture(importer, rule);
                            if (assetChanged)
                                importer.SaveAndReimport();
                        }
                        else
                        {
                            var atlas = AssetDatabase.LoadAssetAtPath<SpriteAtlas>(path);
                            assetChanged = TextureCompressionConfig.ApplyToAtlas(atlas, rule);
                            if (assetChanged)
                            {
                                EditorUtility.SetDirty(atlas);
                                AssetDatabase.SaveAssetIfDirty(atlas);
                                AssetDatabase.ImportAsset(path);
                            }
                        }
                        if (assetChanged)
                            changed++;
                        else
                            unchanged++;
                    }
                    catch (Exception exception)
                    {
                        failed++;
                        Debug.LogError($"[TextureCompression] 处理失败：{path}\n{exception}");
                    }
                }
            }
            finally
            {
                // StopAssetEditing 执行排队的重导入，必须等它结束后再恢复自动预设。
                try
                {
                    if (editingAssets)
                        AssetDatabase.StopAssetEditing();
                }
                finally
                {
                    if (restoreAutoImport && importConfig != null)
                        importConfig.Enabled = true;
                    if (showProgress)
                        EditorUtility.ClearProgressBar();
                }
            }
            return $"已修改 {changed}，无需修改 {unchanged}，失败 {failed}，未处理 {paths.Count - processed}。";
        }
    }
}
