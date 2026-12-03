using System.IO;
using KcpSyncCore.Runtime;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace KcpSyncCore.Editor
{
    /// <summary>
    /// Creates the reproducible demo scene used by both the menu and CI/batch mode.
    /// 场景资产刻意保持最小：只保存一个 NetworkSyncDemo bootstrap，
    /// 相机、灯光、赛道、角色与 HUD 均由 Runtime 在启动时程序化生成。
    /// 菜单与批处理共用同一入口，避免手工场景状态成为不可复现的构建依赖。
    /// </summary>
    public static class DemoSceneBuilder
    {
        public const string ScenePath = "Assets/KcpSyncCore/Scenes/KcpSyncLab.unity";

        [MenuItem("KCP Sync Core/Build Demo Scene")]
        public static void BuildDemoScene()
        {
            EnsureAssetFolder("Assets/KcpSyncCore/Scenes");

            // 从空场景开始，保证重复执行不会携带当前编辑器场景中的隐式对象或引用。
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            scene.name = "KcpSyncLab";

            // 最小 bootstrap：完整演示内容由 NetworkSyncDemo 的运行时表现层创建。
            GameObject bootstrap = new GameObject("KCP Sync Demo");
            bootstrap.AddComponent<NetworkSyncDemo>();

            if (!EditorSceneManager.SaveScene(scene, ScenePath))
            {
                throw new IOException($"Failed to save demo scene to '{ScenePath}'.");
            }

            ConfigureBuildInputs();
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log($"[KCP Sync Core] Demo scene generated: {ScenePath}");
        }

        /// <summary>
        /// Player 构建只要求一个已提交、可读取的 bootstrap 场景。重复删除再创建会产生随机 local fileID，
        /// 使一次无内容变化的构建污染 Git 工作区；因此仅在场景缺失时生成，否则复用已验证资产。
        /// </summary>
        public static void EnsureDemoSceneForBuild()
        {
            if (AssetDatabase.LoadAssetAtPath<SceneAsset>(ScenePath) == null)
            {
                BuildDemoScene();
                return;
            }

            ConfigureBuildInputs();
            AssetDatabase.SaveAssets();
        }

        private static void ConfigureBuildInputs()
        {
            // Build Settings 由脚本写入，使本地菜单和 CI -executeMethod 得到相同入口场景。
            EditorBuildSettings.scenes = new[]
            {
                new EditorBuildSettingsScene(ScenePath, true)
            };

            PlayerSettings.companyName = "futuredo";
            PlayerSettings.productName = "KCP Sync Core - Prediction Lab";
            PlayerSettings.bundleVersion = "1.0.0";
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Standalone, "com.futuredo.kcpsynccore");
        }

        /// <summary>
        /// Batch entry point:
        /// Unity -batchmode -quit -projectPath <path> -executeMethod KcpSyncCore.Editor.DemoSceneBuilder.Execute
        /// 批处理与菜单最终都调用 BuildDemoScene，确保场景生成步骤只有一个事实来源。
        /// </summary>
        public static void Execute()
        {
            BuildDemoScene();
        }

        private static void EnsureAssetFolder(string folderPath)
        {
            string[] parts = folderPath.Split('/');
            string current = parts[0];

            for (int i = 1; i < parts.Length; i++)
            {
                string next = $"{current}/{parts[i]}";
                if (!AssetDatabase.IsValidFolder(next))
                {
                    AssetDatabase.CreateFolder(current, parts[i]);
                }

                current = next;
            }
        }
    }
}
