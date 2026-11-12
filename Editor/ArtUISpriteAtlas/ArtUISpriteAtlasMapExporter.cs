namespace UIR.EditorTools
{
    /// <summary>Art UI 图集映射导出入口，统一复用主工程的导出规则。</summary>
    public static class ArtUISpriteAtlasMapExporter
    {
        /// <summary>直接沿用主工程路径，避免资源目录迁移后两处配置脱节。</summary>
        public const string OutputPath = SpriteAtlasAnalyzer.OutputPath;

        /// <summary>仅导出映射，不重建或打包图集；导出异常继续交由调用方处理。</summary>
        /// <returns>是否成功写出</returns>
        public static bool ExportMap()
        {
            SpriteAtlasAnalyzer.ExportSpriteAtlasMap();
            return true;
        }
    }
}
