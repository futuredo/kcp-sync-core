using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;

namespace KcpSyncCore.Editor
{
    /// <summary>
    /// Development Player 的可复现构建入口。
    /// 每次构建先重新生成最小 bootstrap 场景，再以固定场景、目标与输出路径调用 BuildPipeline；
    /// 不依赖当前打开的场景或操作者手工勾选的 Build Settings。
    /// </summary>
    public static class BuildAutomation
    {
        public const string MacOutput = "Builds/macOS/KcpSyncCoreDemo.app";

        [MenuItem("KCP Sync Core/Build macOS Development Player")]
        public static void BuildMac()
        {
            // 构建前重建场景，确保 Player 使用与 CI 相同的程序化场景定义。
            DemoSceneBuilder.BuildDemoScene();
            Directory.CreateDirectory(Path.GetDirectoryName(MacOutput) ?? "Builds/macOS");
            // Development/AllowDebugging 用于运行时诊断；该构建不包含发布签名或商店配置。
            BuildPlayerOptions options = new BuildPlayerOptions
            {
                scenes = new[] { DemoSceneBuilder.ScenePath },
                locationPathName = MacOutput,
                target = BuildTarget.StandaloneOSX,
                options = BuildOptions.Development | BuildOptions.AllowDebugging
            };

            BuildReport report = BuildPipeline.BuildPlayer(options);
            if (report.summary.result != BuildResult.Succeeded)
            {
                throw new InvalidOperationException($"macOS development build failed: {report.summary.result}");
            }

            UnityEngine.Debug.Log($"[KCP Sync Core] Build succeeded: {Path.GetFullPath(MacOutput)} ({report.summary.totalSize} bytes)");
        }

        /// <summary>
        /// Entry point for -executeMethod KcpSyncCore.Editor.BuildAutomation.BuildMacBatch.
        /// 命令行和菜单共用 BuildMac，避免两套构建参数随时间漂移。
        /// </summary>
        public static void BuildMacBatch()
        {
            BuildMac();
        }
    }
}
