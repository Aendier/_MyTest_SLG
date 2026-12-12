using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace UIR.EditorTools.Git
{
    /// <summary>
    /// UGit 工具入口
    /// </summary>
    public static class GitTools
    {
        private const string ShowLogMenuPath = "Assets/Show log in UGit";
        // 与内置 Show in Explorer 同组，避免自定义项落到 Project 右键菜单底部。
        private const int ShowLogMenuPriority = 20;

        // 项目根目录：从 Assets 向上查找 Git 仓库根（含 .git 的目录），强制去除尾部斜杠
        private static string ProjectRootPath => FindGitWorkingCopyRoot();

        /// <summary>
        /// 从 Assets 目录向上逐级查找 Git 仓库根（包含 .git 文件夹或 gitdir 文件）。
        /// 避免写死目录层级，适配不同路径结构；找不到时兜底为 Assets 上两级。
        /// </summary>
        private static string FindGitWorkingCopyRoot()
        {
            // 从 Assets 的父级（即 Unity 工程目录）开始向上查找
            var dir = new DirectoryInfo(Path.GetFullPath(Path.Combine(Application.dataPath, "..")));

            while (dir != null)
            {
                if (IsGitRoot(dir.FullName))
                {
                    return dir.FullName.TrimEnd('\\', '/');
                }
                dir = dir.Parent;
            }

            // 兜底：沿用原有的 Assets 上两级
            return Path.GetFullPath(Path.Combine(Application.dataPath, "../../"))
                .TrimEnd('\\', '/');
        }

        /// <summary>
        /// .git 可能是目录（普通仓库）或文件（worktree / submodule）。
        /// </summary>
        private static bool IsGitRoot(string dirPath)
        {
            string gitPath = Path.Combine(dirPath, ".git");
            return Directory.Exists(gitPath) || File.Exists(gitPath);
        }

        /// <summary>
        /// 用 Git 仓库根目录打开 UGit。
        /// </summary>
        public static void OpenUGit()
        {
            if (!Directory.Exists(ProjectRootPath))
            {
                EditorUtility.DisplayDialog("打开 UGit", $"Git 仓库根目录不存在:\n{ProjectRootPath}", "确定");
                return;
            }

            UGitHelper.OpenUGitGui(ProjectRootPath);
        }

        [MenuItem(ShowLogMenuPath, false, ShowLogMenuPriority)]
        private static void ShowLogInUGit()
        {
            List<string> assetPaths = GetSelectedAssetPaths();
            if (assetPaths.Count == 0)
            {
                EditorUtility.DisplayDialog(
                    "Show log in UGit",
                    "请先在 Project 面板中选择一个或多个资源。",
                    "确定"
                );
                return;
            }

            if (assetPaths.Count > 3
                && !EditorUtility.DisplayDialog(
                    "Show log in UGit",
                    $"已选择 {assetPaths.Count} 个资源，将同时打开 {assetPaths.Count} 个 UGit 日志窗口。\n\n是否继续？",
                    "继续",
                    "取消"))
            {
                return;
            }

            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            foreach (string assetPath in assetPaths)
            {
                string fullPath = Path.GetFullPath(
                        Path.Combine(projectRoot, assetPath.Replace('/', Path.DirectorySeparatorChar)))
                    .TrimEnd('\\', '/');

                if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
                {
                    Debug.LogWarning($"[UIR/Git] 跳过没有磁盘路径的资源: {assetPath}");
                    continue;
                }

                if (!UGitHelper.ShowLog(fullPath))
                {
                    return;
                }
            }
        }

        [MenuItem(ShowLogMenuPath, true, ShowLogMenuPriority)]
        private static bool ValidateShowLogInUGit()
        {
            return GetSelectedAssetPaths().Count > 0;
        }

        private static List<string> GetSelectedAssetPaths()
        {
            var assetPaths = new List<string>();
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string guid in Selection.assetGUIDs)
            {
                string assetPath = AssetDatabase.GUIDToAssetPath(guid);
                if (!string.IsNullOrEmpty(assetPath) && seenPaths.Add(assetPath))
                {
                    assetPaths.Add(assetPath);
                }
            }

            return assetPaths;
        }
    }
}
