using KcpSyncCore.Runtime;
using UnityEditor;
using UnityEngine;

namespace KcpSyncCore.Editor
{
    /// <summary>
    /// 给录屏与自动化验收提供确定入口；玩家侧仍通过 HUD 按钮或 L 键走同一 ToggleLanguage 实现。
    /// </summary>
    internal static class LocalizationPreview
    {
        private const string MenuPath = "KCP Sync Core/Preview/Toggle HUD Language";

        [MenuItem(MenuPath)]
        private static void ToggleHudLanguage()
        {
            NetworkSyncDemo demo = Object.FindFirstObjectByType<NetworkSyncDemo>();
            if (demo != null)
            {
                // SendMessage 可以调用私有入口，避免仅为 Editor 工具扩大 Runtime 的公共 API。
                demo.SendMessage("ToggleLanguage", SendMessageOptions.RequireReceiver);
            }
        }

        [MenuItem(MenuPath, true)]
        private static bool CanToggleHudLanguage()
        {
            return EditorApplication.isPlaying && Object.FindFirstObjectByType<NetworkSyncDemo>() != null;
        }
    }
}
