using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;

namespace KcpSyncCore.Editor
{
    /// <summary>
    /// Development Player 的可复现构建入口。
    /// 构建时验证已提交的最小 bootstrap 场景，再以固定场景、目标与输出路径调用 BuildPipeline；
    /// 不依赖当前打开的场景或操作者手工勾选的 Build Settings。
    /// </summary>
    public static class BuildAutomation
    {
        public const string MacOutput = "Builds/macOS/KcpSyncCoreDemo.app";
        public const string MacServerOutput = "Builds/macOS/KcpSyncCoreServer.app";
        public const string MacDedicatedServerOutput = "Builds/macOS/KcpSyncCoreDedicatedServer.app";

        [MenuItem("KCP Sync Core/Build macOS Development Player")]
        public static void BuildMac()
        {
            // 场景缺失时才生成；已有场景直接复用，避免无内容变化的构建改写随机 local fileID。
            DemoSceneBuilder.EnsureDemoSceneForBuild();
            Directory.CreateDirectory(Path.GetDirectoryName(MacOutput) ?? "Builds/macOS");
            // Development/AllowDebugging 用于运行时诊断；该构建不包含发布签名或商店配置。
            BuildPlayerOptions options = new BuildPlayerOptions
            {
                scenes = new[] { DemoSceneBuilder.ScenePath },
                locationPathName = MacOutput,
                target = BuildTarget.StandaloneOSX,
                subtarget = (int)StandaloneBuildSubtarget.Player,
                options = BuildOptions.Development | BuildOptions.AllowDebugging
            };

            BuildReport report = BuildPipeline.BuildPlayer(options);
            if (report.summary.result != BuildResult.Succeeded)
            {
                throw new InvalidOperationException($"macOS development build failed: {report.summary.result}");
            }

            UnityEngine.Debug.Log($"[KCP Sync Core] Build succeeded: {Path.GetFullPath(MacOutput)} ({report.summary.totalSize} bytes)");
        }

        [MenuItem("KCP Sync Core/Build macOS Server Player")]
        public static void BuildMacServer()
        {
            DemoSceneBuilder.EnsureDemoSceneForBuild();
            Directory.CreateDirectory(Path.GetDirectoryName(MacServerOutput) ?? "Builds/macOS");
            // 通用 Standalone Player 在所有安装了 macOS Build Support 的开发机上均可生成；
            // 运行时通过 -batchmode -nographics --kcp-server 只启动 DedicatedServerBootstrap。
            BuildPlayerOptions options = new BuildPlayerOptions
            {
                scenes = new[] { DemoSceneBuilder.ScenePath },
                locationPathName = MacServerOutput,
                target = BuildTarget.StandaloneOSX,
                subtarget = (int)StandaloneBuildSubtarget.Player,
                options = BuildOptions.Development | BuildOptions.AllowDebugging
            };

            BuildReport report = BuildPipeline.BuildPlayer(options);
            if (report.summary.result != BuildResult.Succeeded)
            {
                throw new InvalidOperationException($"macOS server Player build failed: {report.summary.result}");
            }

            UnityEngine.Debug.Log(
                $"[KCP Sync Core] Server Player build succeeded: {Path.GetFullPath(MacServerOutput)} " +
                $"({report.summary.totalSize} bytes)");
        }

        [MenuItem("KCP Sync Core/Build macOS Dedicated Server (Module Required)")]
        public static void BuildMacDedicatedServer()
        {
            DemoSceneBuilder.EnsureDemoSceneForBuild();
            Directory.CreateDirectory(Path.GetDirectoryName(MacDedicatedServerOutput) ?? "Builds/macOS");
            BuildPlayerOptions options = new BuildPlayerOptions
            {
                scenes = new[] { DemoSceneBuilder.ScenePath },
                locationPathName = MacDedicatedServerOutput,
                target = BuildTarget.StandaloneOSX,
                subtarget = (int)StandaloneBuildSubtarget.Server,
                options = BuildOptions.Development | BuildOptions.AllowDebugging
            };

            BuildReport report = BuildPipeline.BuildPlayer(options);
            if (report.summary.result != BuildResult.Succeeded)
            {
                throw new InvalidOperationException(
                    "macOS Dedicated Server subtarget build failed. Install the matching Unity Dedicated Server " +
                    $"Build Support module first. Result: {report.summary.result}");
            }

            UnityEngine.Debug.Log(
                $"[KCP Sync Core] Optimized Dedicated Server build succeeded: " +
                $"{Path.GetFullPath(MacDedicatedServerOutput)} ({report.summary.totalSize} bytes)");
        }

        /// <summary>
        /// Entry point for -executeMethod KcpSyncCore.Editor.BuildAutomation.BuildMacBatch.
        /// 命令行和菜单共用 BuildMac，避免两套构建参数随时间漂移。
        /// </summary>
        public static void BuildMacBatch()
        {
            BuildMac();
        }

        /// <summary>Entry point for the portable macOS Server Player.</summary>
        public static void BuildMacServerBatch()
        {
            BuildMacServer();
        }

        /// <summary>Optional optimized Server subtarget; requires the matching Unity module.</summary>
        public static void BuildMacDedicatedServerBatch()
        {
            BuildMacDedicatedServer();
        }
    }
}
