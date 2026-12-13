using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

public static class FallbackVerification
{
    public static IEnumerator Run(BundleVerification.RunResult results)
    {
        BundleVerification.CaseResult setup = new() { name = "fallback-setup-loaded-targets" };
        results.cases.Add(setup);
        IEnumerator test = Test(results, setup);
        try
        {
            while (true)
            {
                bool next;
                try { next = test.MoveNext(); }
                catch (Exception error) { setup.passed = false; setup.error = error.ToString(); Debug.LogException(error); yield break; }
                if (!next) break;
                yield return test.Current;
            }
        }
        finally { (test as IDisposable)?.Dispose(); }
    }

    private static IEnumerator Test(BundleVerification.RunResult results, BundleVerification.CaseResult setup)
    {
        string root = Path.GetDirectoryName(Application.dataPath);
        List<AssetBundle> bundles = new();
        ShadowScene scene = null;
        try
        {
            AssetBundle target = Load(Path.Combine(root, "shader-reference", "fallback-target.bundle"), bundles);
            Shader targetShader = target.LoadAsset<Shader>("assets/fallbacktarget.shader");
            Require(targetShader != null, "Custom fallback asset was not loaded: " + string.Join(", ", target.GetAllAssetNames()));
            Shader foundTarget = Shader.Find("RuntimeBundles/FallbackTarget");
            Require(foundTarget != null, "Custom fallback is not available through Shader.Find; loaded asset name is " + targetShader.name + ".");
            AssetBundle reference = Load(Path.Combine(root, "shader-reference", "fallback-reference.bundle"), bundles);
            AssetBundle standard = Load(Path.Combine(root, "shader-reference", "fallback-standard.bundle"), bundles);
            Material receiver = standard.LoadAsset<Material>("assets/fallbackreceiver.mat");
            Require(receiver != null && Shader.Find("Standard") != null, "Standard fallback is not available through Shader.Find.");
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "--native-identity") >= 0)
                NativeShaderIdentityProbe.Run(results, targetShader, foundTarget, Shader.Find("Standard"));
            scene = new ShadowScene(receiver);
            yield return null;
            setup.passed = true;
            setup.observation = "Shader.Find succeeds for both fallback targets before loading any generated name-only probes. Custom loaded ID=" +
                targetShader.GetInstanceID() + ", found ID=" + foundTarget.GetInstanceID() + ".";
            yield return Check(results, scene, reference.LoadAsset<Shader>("assets/fallbackreference.shader"), "fallback-editor-custom", false, true, false);
            yield return Check(results, scene, standard.LoadAsset<Shader>("assets/fallbackstandardreference.shader"), "fallback-editor-standard", true, true, false);
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "--native-links") >= 0)
            {
                foreach (string name in new[] { "bundle-target", "find-target", "find-standard" })
                {
                    string path = Path.Combine(root, "fallback-probes", "fallback-dependency-native-" + name + ".bundle");
                    AssetBundle probe = AssetBundle.LoadFromMemory(File.ReadAllBytes(path));
                    Require(probe != null, "Native identity experiment bundle did not load: " + name);
                    bundles.Add(probe);
                    yield return Check(results, scene, probe.LoadAsset<Shader>("assets/runtime.shader"),
                        "fallback-native-" + name, name == "find-standard", true, false);
                }
            }
            foreach (string name in new[] { "custom", "standard", "none" })
            {
                AssetBundle probe = AssetBundle.LoadFromMemory(File.ReadAllBytes(Path.Combine(root, "fallback-probes", "fallback-name-" + name + ".bundle")));
                Require(probe != null, "Generated fallback probe bundle did not load.");
                bundles.Add(probe);
                yield return Check(results, scene, probe.LoadAsset<Shader>("assets/runtime.shader"), "fallback-name-only-" + name, name == "standard", false, name == "none");
            }
            foreach (string name in new[] { "custom-linked", "custom-deps-only", "custom-wrong-name", "custom-external-only", "standard-direct", "standard-closure",
                "editor-no-shader-deps", "editor-no-name", "editor-no-bundle-deps", "local-minimal", "local-preloaded" })
            {
                AssetBundle probe = AssetBundle.LoadFromMemory(File.ReadAllBytes(Path.Combine(root, "fallback-probes", "fallback-dependency-" + name + ".bundle")));
                Require(probe != null, "Dependency experiment bundle did not load: " + name);
                bundles.Add(probe);
                bool editor = name.StartsWith("editor-", StringComparison.Ordinal);
                string address = editor ? "assets/fallbackreference.shader" : "assets/runtime.shader";
                bool linked = name == "custom-linked" || name == "editor-no-bundle-deps" || name == "standard-direct" || name == "standard-closure" || name.StartsWith("local-", StringComparison.Ordinal);
                yield return Check(results, scene, probe.LoadAsset<Shader>(address), "fallback-dependency-" + name,
                    name.StartsWith("standard-", StringComparison.Ordinal), linked, !linked);
            }
        }
        finally
        {
            scene?.Dispose();
            for (int i = bundles.Count - 1; i >= 0; i--) bundles[i].Unload(true);
        }
    }

    private static AssetBundle Load(string path, List<AssetBundle> bundles)
    {
        AssetBundle bundle = AssetBundle.LoadFromFile(path);
        Require(bundle != null, "Reference bundle did not load: " + path);
        bundles.Add(bundle);
        return bundle;
    }

    private static IEnumerator Check(BundleVerification.RunResult results, ShadowScene scene, Shader shader, string name, bool standard, bool reference, bool negative)
    {
        BundleVerification.CaseResult result = new() { name = name };
        results.cases.Add(result);
        IEnumerator test = Measure(scene, shader, standard, reference, negative, result);
        try
        {
            while (true)
            {
                bool next;
                try { next = test.MoveNext(); }
                catch (Exception error) { result.error = error.ToString(); Debug.LogException(error); yield break; }
                if (!next) break;
                yield return test.Current;
            }
        }
        finally { (test as IDisposable)?.Dispose(); }
    }

    private static IEnumerator Measure(ShadowScene scene, Shader shader, bool standard, bool reference, bool negative, BundleVerification.CaseResult result)
    {
        Material material = null;
        int previousGlobalLod = Shader.globalMaximumLOD;
        try
        {
            Require(shader != null, "Probe Shader was not loaded.");
            shader.maximumLOD = 1000;
            Shader.globalMaximumLOD = 1000;
            yield return null;
            material = new Material(shader);
            Color primary = scene.RenderMarker(material);
            Require(Near(primary, new Color(0.2f, 0.7f, 0.4f)), "Primary shader did not render its green marker: " + primary);
            float shadow = scene.ShadowContrast(material);
            UnityEngine.Object.DestroyImmediate(material); material = null;
            shader.maximumLOD = standard ? 400 : 200;
            Shader.globalMaximumLOD = standard ? 400 : 200;
            yield return null;
            material = new Material(shader);
            Color fallback = scene.RenderMarker(material);
            bool supported = shader.isSupported;
            bool red = Near(fallback, new Color(0.8f, 0.1f, 0.2f));
            result.observation = "lowLodSupported=" + supported + "; redFallback=" + red + "; pixel=" + fallback +
                "; inheritedShadowContrast=" + shadow.ToString("F4", CultureInfo.InvariantCulture) + "; subshaders=" + shader.subshaderCount;
            if (reference)
            {
                Require(supported && (standard || red), "Editor-built control did not select its fallback. " + result.observation);
                Require(shadow > 0.05f, "Editor-built control did not cast an inherited shadow. " + result.observation);
            }
            if (negative) Require(!red && shadow < 0.02f, "No-fallback control unexpectedly inherited rendering or shadows. " + result.observation);
            // These are observations, not assertions that name-only fallback resolution works.
            result.passed = true;
        }
        finally
        {
            scene.ClearCaster();
            if (material != null) UnityEngine.Object.DestroyImmediate(material);
            if (shader != null) shader.maximumLOD = 1000;
            Shader.globalMaximumLOD = previousGlobalLod;
        }
    }

    private static bool Near(Color actual, Color expected)
    { return Math.Abs(actual.r - expected.r) < 0.03f && Math.Abs(actual.g - expected.g) < 0.03f && Math.Abs(actual.b - expected.b) < 0.03f; }

    private static void Require(bool condition, string message)
    { if (!condition) throw new Exception(message); }

    private sealed class ShadowScene : IDisposable
    {
        private readonly GameObject root;
        private readonly Camera camera;
        private readonly MeshRenderer caster;
        private readonly MeshRenderer marker;
        private readonly RenderTexture target;
        private readonly Texture2D image;
        private readonly List<Mesh> meshes = new();
        private readonly Material receiver;
        private readonly RenderTexture previous;
        private readonly ShadowQuality shadows;
        private readonly ShadowResolution resolution;
        private readonly float distance;
        private readonly int cascades;
        private readonly AmbientMode ambientMode;
        private readonly Color ambient;

        internal ShadowScene(Material receiverTemplate)
        {
            previous = RenderTexture.active;
            shadows = QualitySettings.shadows; resolution = QualitySettings.shadowResolution;
            distance = QualitySettings.shadowDistance; cascades = QualitySettings.shadowCascades;
            ambientMode = RenderSettings.ambientMode; ambient = RenderSettings.ambientLight;
            QualitySettings.shadows = ShadowQuality.All; QualitySettings.shadowResolution = ShadowResolution.High;
            QualitySettings.shadowDistance = 30; QualitySettings.shadowCascades = 0;
            RenderSettings.ambientMode = AmbientMode.Flat; RenderSettings.ambientLight = new Color(0.1f, 0.1f, 0.1f);
            root = new GameObject("FallbackShadowProbe");
            GameObject cameraObject = Child("Camera");
            camera = cameraObject.AddComponent<Camera>();
            camera.enabled = false; camera.orthographic = true; camera.orthographicSize = 3;
            camera.aspect = 1; camera.nearClipPlane = 0.1f; camera.farClipPlane = 20;
            camera.renderingPath = RenderingPath.Forward; camera.cullingMask = 1 << 30;
            camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = Color.black;
            camera.transform.position = new Vector3(0, 8, 0); camera.transform.rotation = Quaternion.Euler(90, 0, 0);
            Light light = Child("Light").AddComponent<Light>();
            light.type = LightType.Directional; light.intensity = 1; light.shadows = LightShadows.Hard;
            light.shadowStrength = 1; light.shadowBias = 0.01f; light.shadowNormalBias = 0;
            light.cullingMask = 1 << 30; light.renderMode = LightRenderMode.ForcePixel;
            light.transform.rotation = Quaternion.Euler(60, -30, 0);
            receiver = new Material(receiverTemplate);
            receiver.SetColor("_Color", Color.white);
            Mesh plane = new()
            {
                vertices = new[] { new Vector3(-5, 0, -5), new Vector3(-5, 0, 5), new Vector3(5, 0, 5), new Vector3(5, 0, -5) },
                triangles = new[] { 0, 1, 2, 0, 2, 3 }
            };
            plane.RecalculateNormals(); meshes.Add(plane);
            GameObject floor = Child("Receiver");
            floor.AddComponent<MeshFilter>().sharedMesh = plane;
            MeshRenderer renderer = floor.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = receiver; renderer.receiveShadows = true; renderer.shadowCastingMode = ShadowCastingMode.Off;
            Mesh cube = new()
            {
                vertices = new[] { new Vector3(-0.5f, -0.5f, -0.5f), new Vector3(0.5f, -0.5f, -0.5f), new Vector3(0.5f, 0.5f, -0.5f), new Vector3(-0.5f, 0.5f, -0.5f),
                    new Vector3(-0.5f, -0.5f, 0.5f), new Vector3(0.5f, -0.5f, 0.5f), new Vector3(0.5f, 0.5f, 0.5f), new Vector3(-0.5f, 0.5f, 0.5f) },
                triangles = new[] { 0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 3, 7, 6, 3, 6, 2, 0, 4, 7, 0, 7, 3, 1, 2, 6, 1, 6, 5 }
            };
            cube.RecalculateNormals(); meshes.Add(cube);
            GameObject cubeObject = Child("Caster"); cubeObject.transform.position = Vector3.up;
            cubeObject.AddComponent<MeshFilter>().sharedMesh = cube;
            caster = cubeObject.AddComponent<MeshRenderer>();
            caster.shadowCastingMode = ShadowCastingMode.ShadowsOnly; caster.receiveShadows = false; caster.enabled = false;
            Mesh quad = new()
            {
                vertices = new[] { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(1, 1, 0), new Vector3(0, 1, 0) },
                triangles = new[] { 0, 1, 2, 0, 2, 3 },
                bounds = new Bounds(Vector3.zero, Vector3.one * 100)
            };
            meshes.Add(quad);
            GameObject display = Child("Marker"); display.layer = 29;
            display.AddComponent<MeshFilter>().sharedMesh = quad;
            marker = display.AddComponent<MeshRenderer>();
            marker.shadowCastingMode = ShadowCastingMode.Off; marker.receiveShadows = false; marker.enabled = false;
            target = new RenderTexture(128, 128, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            target.Create(); camera.targetTexture = target;
            image = new Texture2D(128, 128, TextureFormat.RGB24, false, true);
        }

        private GameObject Child(string name)
        {
            GameObject child = new(name) { layer = 30 };
            child.transform.SetParent(root.transform);
            return child;
        }

        internal Color RenderMarker(Material material)
        {
            try
            {
                camera.cullingMask = 1 << 29;
                marker.sharedMaterial = material; marker.enabled = true;
                camera.Render(); Read();
                return image.GetPixel(64, 64);
            }
            finally
            {
                marker.enabled = false; marker.sharedMaterial = null;
                camera.cullingMask = 1 << 30;
            }
        }

        internal float ShadowContrast(Material material)
        {
            ClearCaster(); camera.Render(); Read(); Color[] baseline = image.GetPixels();
            caster.sharedMaterial = material; caster.enabled = true;
            camera.Render(); Read(); Color[] shadowed = image.GetPixels();
            float contrast = 0;
            for (int i = 0; i < baseline.Length; i++)
                contrast = Math.Max(contrast, (baseline[i].r + baseline[i].g + baseline[i].b - shadowed[i].r - shadowed[i].g - shadowed[i].b) / 3);
            ClearCaster();
            return contrast;
        }

        private void Read()
        {
            RenderTexture.active = target;
            image.ReadPixels(new Rect(0, 0, 128, 128), 0, 0); image.Apply();
        }

        internal void ClearCaster() { caster.enabled = false; caster.sharedMaterial = null; }

        public void Dispose()
        {
            RenderTexture.active = previous;
            UnityEngine.Object.DestroyImmediate(root);
            UnityEngine.Object.DestroyImmediate(receiver);
            foreach (Mesh mesh in meshes) UnityEngine.Object.DestroyImmediate(mesh);
            target.Release(); UnityEngine.Object.DestroyImmediate(target); UnityEngine.Object.DestroyImmediate(image);
            QualitySettings.shadows = shadows; QualitySettings.shadowResolution = resolution;
            QualitySettings.shadowDistance = distance; QualitySettings.shadowCascades = cascades;
            RenderSettings.ambientMode = ambientMode; RenderSettings.ambientLight = ambient;
        }
    }
}
