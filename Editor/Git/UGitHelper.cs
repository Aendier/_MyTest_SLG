using System;
using System.Diagnostics;
using System.IO;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace UIR.EditorTools.Git
{
    /// <summary>
    /// UGit GUI 调用器
    /// 前提：已安装腾讯 UGit（https://ugit.qq.com）
    /// </summary>
    public static class UGitHelper
    {
        // UGit 默认安装路径；找不到时再交给系统 PATH
        private static string UGitExePath
        {
            get
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string[] commonPaths =
                {
                    Path.Combine(localAppData, @"UGit\UGit.exe"),
                    Path.Combine(localAppData, @"ugit\UGit.exe"),
                    Path.Combine(localAppData, @"Programs\UGit\UGit.exe"),
                    Path.Combine(localAppData, @"Programs\ugit\UGit.exe"),
                    @"C:\Program Files\UGit\UGit.exe",
                    @"C:\Program Files\Tencent\UGit\UGit.exe",
                    @"C:\Program Files (x86)\UGit\UGit.exe"
                };

                foreach (var p in commonPaths)
                {
                    if (File.Exists(p)) return p;
                }

                // Squirrel 安装会把真实程序放在 app-版本号 目录下
                string squirrelExe = FindSquirrelUGitExe(Path.Combine(localAppData, "UGit"))
                    ?? FindSquirrelUGitExe(Path.Combine(localAppData, "ugit"));
                if (!string.IsNullOrEmpty(squirrelExe)) return squirrelExe;

                return "UGit.exe";
            }
        }

        /// <summary>
        /// 在 Squirrel 的 app-* 目录中查找 UGit.exe。
        /// </summary>
        private static string FindSquirrelUGitExe(string squirrelRoot)
        {
            if (!Directory.Exists(squirrelRoot)) return null;

            string[] appDirs = Directory.GetDirectories(squirrelRoot, "app-*");
            Array.Sort(appDirs);
            for (int i = appDirs.Length - 1; i >= 0; i--)
            {
                string exe = Path.Combine(appDirs[i], "UGit.exe");
                if (File.Exists(exe)) return exe;
            }

            return null;
        }

        /// <summary>
        /// 打开 UGit GUI，定位到目标路径。
        /// </summary>
        /// <param name="targetPath">目标路径（不带尾部斜杠）</param>
        public static void OpenUGitGui(string targetPath)
        {
            // 强制去除尾部斜杠，避免客户端解析异常
            string cleanPath = targetPath.TrimEnd('\\', '/');
            string arguments = $"\"{cleanPath}\"";

            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = UGitExePath,
                    Arguments = arguments,
                    UseShellExecute = true // 必须为 true 才能弹出 GUI
                };

                Process.Start(startInfo);
                Debug.Log($"[UIR/Git] 已打开 UGit: {cleanPath}");
            }
            catch (Exception e)
            {
                Debug.LogError($"[UIR/Git] 无法启动 UGit: {e.Message}\n请确认已安装 UGit。");
                UnityEditor.EditorUtility.DisplayDialog(
                    "UGit 未找到",
                    "无法启动 UGit 图形界面。\n\n请确认：\n1. 已安装腾讯 UGit\n2. 可从 https://ugit.qq.com 下载安装",
                    "确定"
                );
            }
        }

        /// <summary>
        /// 在 UGit 中显示目标文件或目录的历史。
        /// </summary>
        /// <param name="targetPath">目标文件或目录的绝对路径</param>
        /// <returns>命令是否成功启动</returns>
        public static bool ShowLog(string targetPath)
        {
            string cleanPath = targetPath.TrimEnd('\\', '/');

            if (!File.Exists(cleanPath) && !Directory.Exists(cleanPath))
            {
                Debug.LogError($"[UIR/Git] 目标路径不存在: {cleanPath}");
                UnityEditor.EditorUtility.DisplayDialog(
                    "Show log in UGit",
                    $"无法打开 UGit 日志。\n\n目标路径不存在:\n{cleanPath}",
                    "确定"
                );
                return false;
            }

            if (!TryGetUGitCliPaths(out string exePath, out string cliScriptPath))
            {
                Debug.LogError($"[UIR/Git] 未找到 UGit 命令行入口，无法显示日志: {cleanPath}");
                UnityEditor.EditorUtility.DisplayDialog(
                    "UGit 未找到",
                    $"无法打开 UGit 日志。\n\n目标路径:\n{cleanPath}\n\n请确认已安装最新版腾讯 UGit。",
                    "确定"
                );
                return false;
            }

            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = $"--no-warnings \"{cliScriptPath}\" show-repo-log \"{cleanPath}\"",
                    WorkingDirectory = Path.GetDirectoryName(exePath),
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                // 与 UGit 自带的 ugit.bat 保持一致，用 Electron 的 Node 模式执行 CLI。
                startInfo.EnvironmentVariables["ELECTRON_RUN_AS_NODE"] = "1";

                Process process = Process.Start(startInfo);
                if (process == null)
                {
                    throw new InvalidOperationException("UGit CLI 进程未能启动。");
                }

                Debug.Log($"[UIR/Git] 已在 UGit 中打开日志: {cleanPath}");
                return true;
            }
            catch (Exception e)
            {
                Debug.LogError($"[UIR/Git] 无法打开 UGit 日志: {e.Message}\n目标路径: {cleanPath}");
                UnityEditor.EditorUtility.DisplayDialog(
                    "Show log in UGit",
                    $"无法打开 UGit 日志。\n\n目标路径:\n{cleanPath}\n\n错误信息:\n{e.Message}",
                    "确定"
                );
                return false;
            }
        }

        /// <summary>
        /// 查找同一 UGit 安装目录下的 GUI 程序和 CLI 脚本，避免版本目录不匹配。
        /// </summary>
        private static bool TryGetUGitCliPaths(out string exePath, out string cliScriptPath)
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string[] installRoots =
            {
                Path.Combine(localAppData, @"UGit"),
                Path.Combine(localAppData, @"ugit"),
                Path.Combine(localAppData, @"Programs\UGit"),
                Path.Combine(localAppData, @"Programs\ugit"),
                @"C:\Program Files\UGit",
                @"C:\Program Files\Tencent\UGit",
                @"C:\Program Files (x86)\UGit"
            };

            foreach (string root in installRoots)
            {
                if (TryGetCliPathsFromDirectory(root, out exePath, out cliScriptPath))
                {
                    return true;
                }

                if (!Directory.Exists(root))
                {
                    continue;
                }

                string[] appDirs;
                try
                {
                    appDirs = Directory.GetDirectories(root, "app-*");
                }
                catch (IOException)
                {
                    continue;
                }
                catch (UnauthorizedAccessException)
                {
                    continue;
                }

                Array.Sort(appDirs, StringComparer.OrdinalIgnoreCase);
                for (int i = appDirs.Length - 1; i >= 0; i--)
                {
                    if (TryGetCliPathsFromDirectory(appDirs[i], out exePath, out cliScriptPath))
                    {
                        return true;
                    }
                }
            }

            exePath = null;
            cliScriptPath = null;
            return false;
        }

        private static bool TryGetCliPathsFromDirectory(
            string directory,
            out string exePath,
            out string cliScriptPath)
        {
            exePath = Path.Combine(directory, "UGit.exe");
            cliScriptPath = Path.Combine(directory, @"resources\app\cli.js");
            return File.Exists(exePath) && File.Exists(cliScriptPath);
        }
    }
}
