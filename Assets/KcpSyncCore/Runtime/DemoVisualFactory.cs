using UnityEngine;
using UnityEngine.Rendering;

namespace KcpSyncCore.Runtime
{
    /// <summary>只负责一次性创建 Unity 表现对象；不参与任何确定性逻辑或网络状态推进。</summary>
    internal static class DemoVisualFactory
    {
        internal sealed class Palette
        {
            public Material Arena;
            public Material Grid;
            public Material Predicted;
            public Material Snapshot;
            public Material Authority;
            public Material Target;
            public Material Projectile;
            public Material Warning;
            public Material Dark;
        }

        internal sealed class ArenaView
        {
            public readonly Transform Root;
            private readonly TextMesh _predictedLaneLabel;
            private readonly TextMesh _snapshotLaneLabel;

            public ArenaView(Transform root, TextMesh predictedLaneLabel, TextMesh snapshotLaneLabel)
            {
                Root = root;
                _predictedLaneLabel = predictedLaneLabel;
                _snapshotLaneLabel = snapshotLaneLabel;
            }

            /// <summary>语言切换只更新已缓存的两个 TextMesh，不扫描层级、不创建临时集合。</summary>
            public void ApplyLanguage()
            {
                DemoTextPack text = DemoLocalization.Text;
                ApplyWorldLabel(_predictedLaneLabel, text.Scene.PredictedLane);
                ApplyWorldLabel(_snapshotLaneLabel, text.Scene.SnapshotLane);
            }
        }

        public static Palette CreatePalette()
        {
            return new Palette
            {
                Arena = CreateMaterial("Arena / graphite", new Color(0.035f, 0.055f, 0.075f), 0.2f, 0.72f),
                Grid = CreateMaterial("Grid / cyan", new Color(0.03f, 0.42f, 0.58f), 0.25f, 0.5f, new Color(0.01f, 0.3f, 0.5f) * 1.4f),
                Predicted = CreateMaterial("Predicted / cyan", new Color(0.05f, 0.78f, 1f), 0.4f, 0.35f, new Color(0.02f, 0.55f, 1f) * 1.8f),
                Snapshot = CreateMaterial("Snapshot / amber", new Color(1f, 0.5f, 0.08f), 0.25f, 0.4f, new Color(1f, 0.24f, 0.01f) * 1.3f),
                Authority = CreateTransparentMaterial("Authority ghost", new Color(0.4f, 1f, 0.65f, 0.28f)),
                Target = CreateMaterial("Target / magenta", new Color(1f, 0.08f, 0.48f), 0.55f, 0.28f, new Color(1f, 0.01f, 0.2f) * 2f),
                Projectile = CreateMaterial("Projectile", new Color(0.8f, 0.96f, 1f), 0.15f, 0.15f, new Color(0.15f, 0.75f, 1f) * 2.5f),
                Warning = CreateMaterial("Correction / red", new Color(1f, 0.1f, 0.08f), 0.3f, 0.25f, new Color(1f, 0.02f, 0.01f) * 2.5f),
                Dark = CreateMaterial("Dark trim", new Color(0.008f, 0.018f, 0.03f), 0.55f, 0.75f)
            };
        }

        public static ArenaView CreateArena(Transform parent, Palette palette)
        {
            Transform root = CreateRoot("PROCEDURAL NETWORK LAB", parent);
            CreateBlock("Arena foundation", root, new Vector3(0f, -0.6f, 0f), new Vector3(28f, 1f, 15f), palette.Dark);
            CreateBlock("Arena floor", root, new Vector3(0f, -0.08f, 0f), new Vector3(27.5f, 0.12f, 14.5f), palette.Arena);

            CreateLane(root, palette, "PREDICTED + RECONCILIATION", 3.65f, palette.Predicted);
            CreateLane(root, palette, "RAW SNAPSHOT INTERPOLATION", -3.65f, palette.Snapshot);

            for (int x = -12; x <= 12; x += 2)
            {
                CreateBlock("Tick grid " + x, root, new Vector3(x, 0.006f, 0f), new Vector3(0.018f, 0.015f, 13.6f), palette.Grid);
            }

            for (int z = -6; z <= 6; z += 2)
            {
                CreateBlock("Time grid " + z, root, new Vector3(0f, 0.008f, z), new Vector3(26f, 0.012f, 0.016f), palette.Grid);
            }

            for (int side = -1; side <= 1; side += 2)
            {
                CreateBlock("Side rail", root, new Vector3(0f, 0.35f, side * 7.2f), new Vector3(28f, 0.7f, 0.18f), palette.Dark);
                for (int x = -13; x <= 13; x += 2)
                {
                    CreateBlock("Telemetry pylon", root, new Vector3(x, 0.65f, side * 7.05f), new Vector3(0.12f, 1.25f, 0.12f), palette.Grid);
                }
            }

            CreateBlock("Center divider", root, new Vector3(0f, 0.18f, 0f), new Vector3(27.5f, 0.32f, 0.11f), palette.Grid);
            TextMesh predictedLabel = CreateWorldLabel("Predicted lane label", root, new Vector3(-12.1f, 0.05f, 2.15f), new Color(0.1f, 0.85f, 1f));
            TextMesh snapshotLabel = CreateWorldLabel("Snapshot lane label", root, new Vector3(-12.1f, 0.05f, -5.2f), new Color(1f, 0.54f, 0.13f));
            ArenaView arena = new ArenaView(root, predictedLabel, snapshotLabel);
            arena.ApplyLanguage();
            return arena;
        }

        public static Transform CreateAvatar(string name, Transform parent, Material material, bool ghost)
        {
            Transform root = CreateRoot(name, parent);
            GameObject body = CreatePrimitive(name + " body", PrimitiveType.Capsule, root, new Vector3(0f, 0.82f, 0f), new Vector3(0.72f, 0.82f, 0.72f), material, false);
            body.transform.localRotation = Quaternion.Euler(0f, 0f, 0f);
            CreatePrimitive(name + " visor", PrimitiveType.Cube, root, new Vector3(0f, 1.08f, 0.34f), new Vector3(0.46f, 0.18f, 0.12f), ghost ? material : CreateMaterial(name + " visor mat", new Color(0.01f, 0.03f, 0.05f), 0.7f, 0.2f), false);
            CreatePrimitive(name + " left boot", PrimitiveType.Cube, root, new Vector3(-0.22f, 0.2f, 0f), new Vector3(0.26f, 0.22f, 0.38f), material, false);
            CreatePrimitive(name + " right boot", PrimitiveType.Cube, root, new Vector3(0.22f, 0.2f, 0f), new Vector3(0.26f, 0.22f, 0.38f), material, false);

            LineRenderer line = root.gameObject.AddComponent<LineRenderer>();
            line.useWorldSpace = false;
            line.positionCount = 2;
            line.SetPosition(0, new Vector3(0f, 0.05f, 0f));
            line.SetPosition(1, new Vector3(0f, 0.05f, 1.25f));
            line.startWidth = ghost ? 0.025f : 0.045f;
            line.endWidth = 0.01f;
            line.material = material;
            line.shadowCastingMode = ShadowCastingMode.Off;
            line.receiveShadows = false;
            return root;
        }

        public static Transform CreateTarget(string name, Transform parent, Material targetMaterial, Material trimMaterial)
        {
            Transform root = CreateRoot(name, parent);
            CreatePrimitive(name + " core", PrimitiveType.Sphere, root, new Vector3(0f, 0.82f, 0f), new Vector3(0.78f, 0.78f, 0.78f), targetMaterial, false);
            CreatePrimitive(name + " ring A", PrimitiveType.Cylinder, root, new Vector3(0f, 0.82f, 0f), new Vector3(1.25f, 0.035f, 1.25f), trimMaterial, false).transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            CreatePrimitive(name + " ring B", PrimitiveType.Cylinder, root, new Vector3(0f, 0.82f, 0f), new Vector3(1.02f, 0.03f, 1.02f), targetMaterial, false).transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
            CreateBlock(name + " base", root, new Vector3(0f, 0.12f, 0f), new Vector3(1.4f, 0.22f, 1.4f), trimMaterial);
            return root;
        }

        public static Camera CreateCamera(Transform parent)
        {
            GameObject cameraObject = new GameObject("Simulation Camera");
            cameraObject.transform.SetParent(parent, false);
            cameraObject.transform.position = new Vector3(0f, 15.5f, -16.5f);
            cameraObject.transform.LookAt(new Vector3(0f, 0f, 0f));
            Camera camera = cameraObject.AddComponent<Camera>();
            camera.fieldOfView = 51f;
            camera.nearClipPlane = 0.1f;
            camera.farClipPlane = 100f;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.008f, 0.014f, 0.026f);
            camera.allowHDR = true;
            camera.depth = 10f;
            return camera;
        }

        public static void CreateLighting(Transform parent)
        {
            GameObject key = new GameObject("Key light");
            key.transform.SetParent(parent, false);
            key.transform.rotation = Quaternion.Euler(48f, -32f, 0f);
            Light keyLight = key.AddComponent<Light>();
            keyLight.type = LightType.Directional;
            keyLight.color = new Color(0.57f, 0.75f, 1f);
            keyLight.intensity = 1.25f;
            keyLight.shadows = LightShadows.Soft;

            CreatePointLight("Cyan telemetry light", parent, new Vector3(-8f, 4f, 4f), new Color(0.02f, 0.62f, 1f), 9f, 16f);
            CreatePointLight("Magenta target light", parent, new Vector3(8f, 3f, -2f), new Color(1f, 0.02f, 0.38f), 7f, 13f);
            RenderSettings.ambientLight = new Color(0.11f, 0.15f, 0.21f);
            RenderSettings.fog = true;
            RenderSettings.fogColor = new Color(0.008f, 0.014f, 0.026f);
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogDensity = 0.012f;
        }

        private static void CreateLane(Transform parent, Palette palette, string name, float z, Material accent)
        {
            CreateBlock(name + " runway", parent, new Vector3(0f, 0f, z), new Vector3(26.5f, 0.08f, 5.8f), palette.Arena);
            CreateBlock(name + " left boundary", parent, new Vector3(0f, 0.07f, z - 2.76f), new Vector3(26.4f, 0.08f, 0.055f), accent);
            CreateBlock(name + " right boundary", parent, new Vector3(0f, 0.07f, z + 2.76f), new Vector3(26.4f, 0.08f, 0.055f), accent);
        }

        private static Transform CreateRoot(string name, Transform parent)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            return go.transform;
        }

        private static GameObject CreateBlock(string name, Transform parent, Vector3 localPosition, Vector3 localScale, Material material)
        {
            return CreatePrimitive(name, PrimitiveType.Cube, parent, localPosition, localScale, material, false);
        }

        private static GameObject CreatePrimitive(string name, PrimitiveType type, Transform parent, Vector3 localPosition, Vector3 localScale, Material material, bool keepCollider)
        {
            GameObject go = GameObject.CreatePrimitive(type);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPosition;
            go.transform.localScale = localScale;
            Renderer renderer = go.GetComponent<Renderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = true;
            if (!keepCollider)
            {
                Collider collider = go.GetComponent<Collider>();
                if (collider != null)
                {
                    Object.Destroy(collider);
                }
            }
            return go;
        }

        private static TextMesh CreateWorldLabel(string name, Transform parent, Vector3 position, Color color)
        {
            GameObject labelObject = new GameObject(name);
            labelObject.transform.SetParent(parent, false);
            labelObject.transform.localPosition = position;
            labelObject.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            TextMesh label = labelObject.AddComponent<TextMesh>();
            label.fontSize = 48;
            label.characterSize = 0.115f;
            label.anchor = TextAnchor.UpperLeft;
            label.alignment = TextAlignment.Left;
            label.color = color;
            Font runtimeFont = DemoLocalization.RuntimeFont;
            if (runtimeFont != null)
            {
                label.font = runtimeFont;
                label.GetComponent<MeshRenderer>().sharedMaterial = runtimeFont.material;
            }
            return label;
        }

        private static void ApplyWorldLabel(TextMesh label, string text)
        {
            label.text = text;
            Font runtimeFont = DemoLocalization.RuntimeFont;
            if (runtimeFont != null && label.font != runtimeFont)
            {
                label.font = runtimeFont;
                label.GetComponent<MeshRenderer>().sharedMaterial = runtimeFont.material;
            }
        }

        private static void CreatePointLight(string name, Transform parent, Vector3 position, Color color, float intensity, float range)
        {
            GameObject lightObject = new GameObject(name);
            lightObject.transform.SetParent(parent, false);
            lightObject.transform.localPosition = position;
            Light light = lightObject.AddComponent<Light>();
            light.type = LightType.Point;
            light.color = color;
            light.intensity = intensity;
            light.range = range;
            light.shadows = LightShadows.None;
        }

        private static Material CreateMaterial(string name, Color color, float metallic, float smoothness, Color? emission = null)
        {
            Shader shader = FindLitShader();
            Material material = new Material(shader) { name = name };
            SetColor(material, color);
            if (material.HasProperty("_Metallic")) material.SetFloat("_Metallic", metallic);
            if (material.HasProperty("_Smoothness")) material.SetFloat("_Smoothness", smoothness);
            if (material.HasProperty("_Glossiness")) material.SetFloat("_Glossiness", smoothness);
            if (emission.HasValue)
            {
                material.EnableKeyword("_EMISSION");
                if (material.HasProperty("_EmissionColor")) material.SetColor("_EmissionColor", emission.Value);
            }
            return material;
        }

        private static Material CreateTransparentMaterial(string name, Color color)
        {
            Material material = CreateMaterial(name, color, 0f, 0.4f, new Color(color.r, color.g, color.b) * 0.4f);
            material.SetOverrideTag("RenderType", "Transparent");
            if (material.HasProperty("_Surface")) material.SetFloat("_Surface", 1f);
            if (material.HasProperty("_Mode")) material.SetFloat("_Mode", 3f);
            if (material.HasProperty("_Blend")) material.SetFloat("_Blend", 0f);
            if (material.HasProperty("_SrcBlend")) material.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            if (material.HasProperty("_DstBlend")) material.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            if (material.HasProperty("_ZWrite")) material.SetFloat("_ZWrite", 0f);
            material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            material.EnableKeyword("_ALPHABLEND_ON");
            material.renderQueue = (int)RenderQueue.Transparent;
            return material;
        }

        private static Shader FindLitShader()
        {
            Shader shader = Resources.Load<Shader>("KcpSyncRuntimeLit");
            if (shader == null) shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Standard");
            if (shader == null) shader = Shader.Find("Unlit/Color");
            if (shader == null) shader = Shader.Find("Hidden/InternalErrorShader");
            return shader;
        }

        private static void SetColor(Material material, Color color)
        {
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
            if (material.HasProperty("_Color")) material.SetColor("_Color", color);
        }
    }
}
