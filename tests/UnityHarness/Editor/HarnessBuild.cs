using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public static class HarnessBuild
{
    public static void Build()
    {
        string output = Environment.GetEnvironmentVariable("RUNTIME_BUNDLES_PLAYER_OUTPUT");
        if (string.IsNullOrEmpty(output)) throw new InvalidOperationException("Missing player output path.");
        Directory.CreateDirectory(Path.GetDirectoryName(output));
        string referenceSource = "Assets/ReferenceVideo.mp4";
        if (File.Exists(referenceSource))
        {
            VideoClipImporter importer = (VideoClipImporter)AssetImporter.GetAtPath(referenceSource);
            VideoImporterTargetSettings settings = importer.defaultTargetSettings;
            settings.enableTranscoding = false;
            importer.defaultTargetSettings = settings;
            importer.SaveAndReimport();
            string referenceOutput = Path.Combine(Path.GetDirectoryName(output), "reference");
            Directory.CreateDirectory(referenceOutput);
            if (BuildPipeline.BuildAssetBundles(referenceOutput, new[] { new AssetBundleBuild
            {
                assetBundleName = "video.bundle", assetNames = new[] { referenceSource }
            } }, BuildAssetBundleOptions.UncompressedAssetBundle, BuildTarget.StandaloneWindows64) == null)
                throw new InvalidOperationException("Reference video bundle build failed.");
        }
        Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        BundleVerification verifier = new GameObject("BundleVerification").AddComponent<BundleVerification>();
        verifier.fallbackFindTarget = AssetDatabase.LoadAssetAtPath<Shader>("Assets/FallbackTarget.shader");
        verifier.fallbackFindStandard = Shader.Find("Standard");
        EditorSceneManager.SaveScene(scene, "Assets/Verification.unity");
        PlayerSettings.companyName = "RuntimeBundles";
        PlayerSettings.productName = "RuntimeBundlesVerification";
        PlayerSettings.runInBackground = true;
        PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
        PlayerSettings.defaultScreenWidth = 320;
        PlayerSettings.defaultScreenHeight = 240;
        bool il2cpp = Environment.GetEnvironmentVariable("RUNTIME_BUNDLES_SCRIPTING_BACKEND") == "IL2CPP";
        PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, il2cpp ? ScriptingImplementation.IL2CPP : ScriptingImplementation.Mono2x);
        PlayerSettings.SetManagedStrippingLevel(NamedBuildTarget.Standalone, il2cpp ? ManagedStrippingLevel.Low : ManagedStrippingLevel.Disabled);
        PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64,
            new[] { UnityEngine.Rendering.GraphicsDeviceType.Direct3D11, UnityEngine.Rendering.GraphicsDeviceType.Direct3D12 });
        BuildShaderReference(output);
        BuildReport report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = new[] { "Assets/Verification.unity" },
            locationPathName = output,
            target = BuildTarget.StandaloneWindows64,
            options = BuildOptions.StrictMode
        });
        if (report.summary.result != BuildResult.Succeeded)
            throw new InvalidOperationException("Player build failed: " + report.summary.result);
    }

    private static void BuildShaderReference(string output)
    {
        string directory = Path.Combine(Path.GetDirectoryName(output), "shader-reference");
        Directory.CreateDirectory(directory);
        AssetBundleBuild definition = new()
        {
            assetBundleName = "shader.bundle",
            assetNames = new[] { "Assets/ReferenceShader.shader" }
        };
        AssetBundleBuild bindings = new()
        {
            assetBundleName = "bindings.bundle",
            assetNames = new[] { "Assets/BindingsReference.shader" }
        };
        AssetBundleBuild compute = new()
        {
            assetBundleName = "compute.bundle",
            assetNames = new[] { "Assets/ComputeReference.compute" }
        };
        AssetBundleBuild shaderLab = new()
        {
            assetBundleName = "shaderlab.bundle",
            assetNames = new[] { "Assets/ShaderLabReference.shader" }
        };
        Material receiver = new(Shader.Find("Standard"));
        receiver.SetFloat("_Glossiness", 0);
        if (AssetDatabase.LoadAssetAtPath<Material>("Assets/FallbackReceiver.mat") != null)
            AssetDatabase.DeleteAsset("Assets/FallbackReceiver.mat");
        AssetDatabase.CreateAsset(receiver, "Assets/FallbackReceiver.mat");
        QualitySettings.shadows = ShadowQuality.All;
        AssetBundleBuild fallbackTarget = new() { assetBundleName = "fallback-target.bundle", assetNames = new[] { "Assets/FallbackTarget.shader" } };
        AssetBundleBuild fallback = new() { assetBundleName = "fallback-reference.bundle", assetNames = new[] { "Assets/FallbackReference.shader" } };
        AssetBundleBuild standard = new() { assetBundleName = "fallback-standard.bundle", assetNames = new[] { "Assets/FallbackStandardReference.shader", "Assets/FallbackReceiver.mat" } };
        if (BuildPipeline.BuildAssetBundles(directory, new[] { definition, bindings, compute, shaderLab, fallbackTarget, fallback, standard },
            BuildAssetBundleOptions.UncompressedAssetBundle, BuildTarget.StandaloneWindows64) == null)
            throw new InvalidOperationException("Reference shader bundle build failed.");
    }
}
