using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class HarnessBuild
{
    public static void Build()
    {
        string output = Environment.GetEnvironmentVariable("RUNTIME_BUNDLES_PLAYER_OUTPUT");
        if (string.IsNullOrEmpty(output)) throw new InvalidOperationException("Missing player output path.");
        Directory.CreateDirectory(Path.GetDirectoryName(output));
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        new GameObject("BundleVerification").AddComponent<BundleVerification>();
        EditorSceneManager.SaveScene(scene, "Assets/Verification.unity");
        PlayerSettings.companyName = "RuntimeBundles";
        PlayerSettings.productName = "RuntimeBundlesVerification";
        PlayerSettings.runInBackground = true;
        PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
        PlayerSettings.defaultScreenWidth = 320;
        PlayerSettings.defaultScreenHeight = 240;
        PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, ScriptingImplementation.Mono2x);
        PlayerSettings.SetManagedStrippingLevel(NamedBuildTarget.Standalone, ManagedStrippingLevel.Disabled);
        PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64,
            new[] { UnityEngine.Rendering.GraphicsDeviceType.Direct3D11 });
        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = new[] { "Assets/Verification.unity" },
            locationPathName = output,
            target = BuildTarget.StandaloneWindows64,
            options = BuildOptions.Development | BuildOptions.StrictMode
        });
        if (report.summary.result != BuildResult.Succeeded)
            throw new InvalidOperationException("Player build failed: " + report.summary.result);
    }
}
