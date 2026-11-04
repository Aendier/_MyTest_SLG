using System;
using System.Collections.Generic;
using Sirenix.OdinInspector;
using UnityEditor;
using UnityEditor.U2D;
using UnityEngine;
using UnityEngine.U2D;

namespace UIR.EditorTools
{
    public enum TextureCompressionPlatform
    {
        Android,
        iPhone,
        Both
    }

    [Serializable]
    public sealed class TextureCompressionRule
    {
        [LabelText("规则名称")]
        public string RuleName = "新压缩规则";

        [LabelText("启用规则")]
        public bool Enabled = true;

        [LabelText("文件夹列表")]
        [Tooltip("同一套压缩格式可关联多个文件夹；重叠规则按列表顺序匹配")]
        public List<DefaultAsset> Folders = new List<DefaultAsset>();

        [LabelText("包含子文件夹")]
        public bool IncludeSubfolders = true;

        [LabelText("目标平台")]
        public TextureCompressionPlatform Platform = TextureCompressionPlatform.Android;

        [LabelText("压缩格式")]
        public TextureImporterFormat Format = TextureImporterFormat.ASTC_8x8;

        [LabelText("包含 Sprite Atlas")]
        [Tooltip("同时处理所选目录中的图集；无需为了修改图集而修改 Sprite 源图")]
        public bool IncludeSpriteAtlases;

        public bool Matches(string assetPath)
        {
            if (!Enabled || Folders == null || string.IsNullOrEmpty(assetPath))
                return false;

            foreach (DefaultAsset folderAsset in Folders)
            {
                if (folderAsset == null)
                    continue;
                string folder = AssetDatabase.GetAssetPath(folderAsset);
                if (!AssetDatabase.IsValidFolder(folder))
                    continue;
                folder = folder.Replace('\\', '/').TrimEnd('/');
                if (IncludeSubfolders && assetPath.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase))
                    return true;
                int slash = assetPath.LastIndexOf('/');
                if (!IncludeSubfolders && slash >= 0 && assetPath.Substring(0, slash).Equals(folder, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }
    }

    /// <summary>独立保存压缩规则，只由窗口手动应用，不参与图片自动导入。</summary>
    public sealed class TextureCompressionConfig : ScriptableObject
    {
        public const string AssetPath = "Assets/_MyTest_SLG/Editor/TextureCompressionConfig.asset";

        [LabelText("压缩规则列表")]
        [Tooltip("第一条命中规则生效；每条规则有独立的格式和文件夹列表")]
        public List<TextureCompressionRule> Rules = new List<TextureCompressionRule>();

        public static TextureCompressionConfig LoadOrCreate()
        {
            var config = AssetDatabase.LoadAssetAtPath<TextureCompressionConfig>(AssetPath);
            if (config != null)
                return config;
            config = CreateInstance<TextureCompressionConfig>();
            AssetDatabase.CreateAsset(config, AssetPath);
            AssetDatabase.SaveAssetIfDirty(config);
            return config;
        }

        public TextureCompressionRule FindRule(string assetPath)
        {
            if (Rules == null)
                return null;
            foreach (TextureCompressionRule rule in Rules)
            {
                if (rule != null && rule.Matches(assetPath))
                    return rule;
            }
            return null;
        }

        public List<string> FindCandidateAssetPaths()
        {
            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool includeAtlases = false;
            if (Rules != null)
            {
                foreach (TextureCompressionRule rule in Rules)
                {
                    if (rule == null || !rule.Enabled)
                        continue;
                    includeAtlases |= rule.IncludeSpriteAtlases;
                    if (rule.Folders == null)
                        continue;
                    foreach (DefaultAsset folder in rule.Folders)
                    {
                        if (folder == null)
                            continue;
                        string path = AssetDatabase.GetAssetPath(folder);
                        if (AssetDatabase.IsValidFolder(path))
                            folders.Add(path);
                    }
                }
            }
            // 无有效目录时直接返回，避免 FindAssets 的空目录参数扫描整个工程。
            if (folders.Count == 0)
                return new List<string>();

            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string[] searchFolders = new List<string>(folders).ToArray();
            foreach (string guid in AssetDatabase.FindAssets("t:Texture2D", searchFolders))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (AssetImporter.GetAtPath(path) is TextureImporter && FindRule(path) != null)
                    paths.Add(path);
            }
            if (includeAtlases)
            {
                foreach (string guid in AssetDatabase.FindAssets("t:SpriteAtlas", searchFolders))
                {
                    string path = AssetDatabase.GUIDToAssetPath(guid);
                    TextureCompressionRule rule = FindRule(path);
                    if (rule != null && rule.IncludeSpriteAtlases)
                        paths.Add(path);
                }
            }
            var result = new List<string>(paths);
            result.Sort(StringComparer.Ordinal);
            return result;
        }

        public static bool ApplyToTexture(TextureImporter importer, TextureCompressionRule rule)
        {
            if (importer == null || rule == null || !rule.Enabled)
                return false;
            return ApplyPlatformFormat(rule, importer.GetPlatformTextureSettings,
                importer.GetDefaultPlatformTextureSettings, importer.SetPlatformTextureSettings);
        }

        public static bool ApplyToAtlas(SpriteAtlas atlas, TextureCompressionRule rule)
        {
            if (atlas == null || rule == null || !rule.Enabled || !rule.IncludeSpriteAtlases)
                return false;
            return ApplyPlatformFormat(rule, atlas.GetPlatformSettings,
                () => atlas.GetPlatformSettings("DefaultTexturePlatform"), atlas.SetPlatformSettings);
        }

        private static bool ApplyPlatformFormat(TextureCompressionRule rule,
            Func<string, TextureImporterPlatformSettings> getSettings,
            Func<TextureImporterPlatformSettings> getDefaultSettings,
            Action<TextureImporterPlatformSettings> setSettings)
        {
            string[] platforms = rule.Platform == TextureCompressionPlatform.Both
                ? new[] { "Android", "iPhone" } : new[] { rule.Platform.ToString() };
            bool changed = false;
            foreach (string platform in platforms)
            {
                TextureImporterPlatformSettings settings = getSettings(platform);
                if (settings.overridden && settings.format == rule.Format)
                    continue;
                // 第一次开启 Override 时复制实际生效的默认设置，保留当前尺寸和编码质量。
                if (!settings.overridden)
                {
                    settings = getDefaultSettings();
                    settings.name = platform;
                }
                settings.overridden = true;
                settings.format = rule.Format;
                setSettings(settings);
                changed = true;
            }
            return changed;
        }
    }
}
