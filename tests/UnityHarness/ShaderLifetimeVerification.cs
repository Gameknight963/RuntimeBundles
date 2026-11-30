using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using RuntimeBundles;
using UnityEngine;

public static class ShaderLifetimeVerification
{
    // Explicit roots: UnloadUnusedAssets does not inspect coroutine locals or the execution stack.
    private static State active;

    private sealed class State
    {
        internal Shader shader;
        internal ComputeShader compute;
        internal Material material;
        internal RenderTexture target;
        internal Texture2D image;
        internal int shaderId;
        internal int computeId;
        internal RenderTexture previous;
        internal AssetCreationRequest<Shader> shaderRequest;
        internal AssetCreationRequest<ComputeShader> computeRequest;
    }

    public static IEnumerator Run(BundleVerification.CaseResult result, bool reference, bool useApi = false, bool asynchronous = false)
    {
        IEnumerator test = Test(result, reference, useApi, asynchronous);
        try
        {
            while (true)
            {
                bool next;
                try { next = test.MoveNext(); }
                catch (Exception ex) { result.error = ex.ToString(); Debug.LogException(ex); yield break; }
                if (!next) break;
                yield return test.Current;
            }
            result.passed = true;
        }
        finally { (test as IDisposable)?.Dispose(); }
    }

    private static IEnumerator Test(BundleVerification.CaseResult result, bool reference, bool useApi, bool asynchronous)
    {
        active = new State { previous = RenderTexture.active };
        try
        {
            if (useApi)
            {
                int baseline = AssetBundle.GetAllLoadedAssetBundles().Count();
                if (asynchronous)
                {
                    active.shaderRequest = Shaders.CreateAsync(CreateShaderDefinition(), "detached-api-shader");
                    active.computeRequest = ComputeShaders.CreateAsync(CreateComputeDefinition(), "detached-api-compute");
                    yield return active.shaderRequest;
                    yield return active.computeRequest;
                    if (active.shaderRequest.Error != null) throw active.shaderRequest.Error;
                    if (active.computeRequest.Error != null) throw active.computeRequest.Error;
                    active.shader = active.shaderRequest.Result;
                    active.compute = active.computeRequest.Result;
                    active.shaderRequest = null;
                    active.computeRequest = null;
                }
                else
                {
                    active.shader = Shaders.Create(CreateShaderDefinition(), "detached-api-shader");
                    active.compute = ComputeShaders.Create(CreateComputeDefinition(), "detached-api-compute");
                }
                Require(AssetBundle.GetAllLoadedAssetBundles().Count() == baseline, "Shader creation retained its AssetBundle.");
                active.shaderId = active.shader.GetInstanceID();
                active.computeId = active.compute.GetInstanceID();
                PrepareRendering();
            }
            else LoadDetached(reference);
            CheckRendering(reference);
            CheckCompute();
            active.shader = null;
            GC.Collect();
            yield return Resources.UnloadUnusedAssets();
            yield return null;
            Require(active.material.shader != null && active.material.shader.GetInstanceID() == active.shaderId,
                "Shader was lost while still referenced by a Material.");
            CheckRendering(reference);
            CheckCompute();

            // A new material must also work after the original bundle has gone away.
            active.shader = active.material.shader;
            UnityEngine.Object.DestroyImmediate(active.material);
            active.material = new Material(active.shader);
            active.shader = null;
            CheckRendering(reference);

            DropReferences();
            GC.Collect();
            yield return Resources.UnloadUnusedAssets();
            yield return null;
            GC.Collect();
            bool shaderRemains = Contains<Shader>(active.shaderId);
            bool computeRemains = Contains<ComputeShader>(active.computeId);
            if (useApi) Require(!shaderRemains && !computeRemains, "Shader creation kept unused assets alive after bundle unloading.");
            result.observation = "Rendering, fresh materials, compute kernels and keyword variants work after Unload(false), including rooted unused-asset cleanup. " +
                "After dropping references and unused-asset cleanup: Shader " + (shaderRemains ? "remains loaded" : "unloaded") +
                "; ComputeShader " + (computeRemains ? "remains loaded" : "unloaded") + ".";
        }
        finally
        {
            RenderTexture.active = active.previous;
            DropReferences();
            DestroyRemaining<Shader>(active.shaderId);
            DestroyRemaining<ComputeShader>(active.computeId);
            active = null;
        }
    }

    private static void LoadDetached(bool reference)
    {
        AssetBundle bundle = null;
        try
        {
            if (reference)
            {
                bundle = AssetBundle.LoadFromFile(ReferencePath("shader.bundle"));
                Require(bundle != null, "Reference Shader bundle could not load.");
                active.shader = bundle.LoadAsset<Shader>("assets/referenceshader.shader");
            }
            else
            {
                bundle = AssetBundle.LoadFromMemory(ShaderBundleBuilder.Build(Application.unityVersion, "detached-shader", CreateShaderDefinition()));
                Require(bundle != null, "Generated Shader bundle could not load.");
                active.shader = bundle.LoadAsset<Shader>("assets/runtime.shader");
            }
            Require(active.shader != null, "Shader was not loaded.");
            active.shaderId = active.shader.GetInstanceID();
            bundle.Unload(false); bundle = null;
            Require(active.shader != null && active.shader.isSupported, "Shader did not survive Unload(false).");
            // First GPU use and material creation happen only after Unload(false).
            PrepareRendering();

            if (reference)
            {
                bundle = AssetBundle.LoadFromFile(ReferencePath("compute.bundle"));
                Require(bundle != null, "Reference ComputeShader bundle could not load.");
                active.compute = bundle.LoadAsset<ComputeShader>("assets/computereference.compute");
            }
            else
            {
                bundle = AssetBundle.LoadFromMemory(ComputeShaderBundleBuilder.Build(Application.unityVersion, "detached-compute", CreateComputeDefinition()));
                Require(bundle != null, "Generated ComputeShader bundle could not load.");
                active.compute = bundle.LoadAsset<ComputeShader>("assets/runtime.compute");
            }
            Require(active.compute != null, "ComputeShader was not loaded.");
            active.computeId = active.compute.GetInstanceID();
            bundle.Unload(false); bundle = null;
            Require(active.compute != null, "ComputeShader did not survive Unload(false).");
        }
        finally { if (bundle != null) bundle.Unload(true); }
    }

    private static ShaderDefinition CreateShaderDefinition()
    {
        string source = ShaderVerification.Source.Replace("return float4(0.2, 0.7, 0.4, 1.0);", @"
#ifdef RED
return float4(0.8, 0.1, 0.2, 1.0);
#else
return float4(0.2, 0.7, 0.4, 1.0);
#endif
");
        return new ShaderDefinition
        {
            Keywords = new[] { "RED" },
            Passes = new[] { new ShaderPass { Source = source }, new ShaderPass { Source = source, Name = "second" } }
        };
    }

    private static ComputeShaderDefinition CreateComputeDefinition()
    {
        return new ComputeShaderDefinition
        {
            Source = ComputeVerification.Source,
            Kernels = new[] { "Fill", "Scale", "CopyTexture", "CopyRaw", "Constants" },
            Keywords = new[] { "TRIPLE", "DOUBLE" }
        };
    }

    private static void PrepareRendering()
    {
        active.material = new Material(active.shader);
        active.target = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
        active.target.Create();
        active.image = new Texture2D(32, 32, TextureFormat.RGB24, false, true);
    }

    private static void CheckRendering(bool reference)
    {
        CheckPixel(new Color(0.2f, 0.7f, 0.4f), 0);
        if (reference) return;
        active.material.EnableKeyword("RED");
        CheckPixel(new Color(0.8f, 0.1f, 0.2f), 0);
        CheckPixel(new Color(0.8f, 0.1f, 0.2f), 1);
        active.material.DisableKeyword("RED");
    }

    private static void CheckPixel(Color expected, int pass)
    {
        RenderTexture.active = active.target;
        GL.Clear(false, true, Color.black);
        Graphics.Blit(Texture2D.whiteTexture, active.target, active.material, pass);
        RenderTexture.active = active.target;
        active.image.ReadPixels(new Rect(0, 0, 32, 32), 0, 0); active.image.Apply();
        Color pixel = active.image.GetPixel(16, 16);
        Require(Math.Abs(pixel.r - expected.r) < 0.02f && Math.Abs(pixel.g - expected.g) < 0.02f && Math.Abs(pixel.b - expected.b) < 0.02f,
            "Detached Shader rendered " + pixel + "; expected " + expected);
    }

    private static void CheckCompute()
    {
        ComputeVerification.CheckFill(active.compute, 0.25f, 1);
        active.compute.EnableKeyword("DOUBLE");
        ComputeVerification.CheckFill(active.compute, 0.75f, 2);
        active.compute.EnableKeyword("TRIPLE");
        ComputeVerification.CheckFill(active.compute, 1.25f, 6);
        active.compute.DisableKeyword("DOUBLE");
        ComputeVerification.CheckFill(active.compute, 1.5f, 3);
        active.compute.DisableKeyword("TRIPLE");
        ComputeVerification.CheckScale(active.compute);
        ComputeVerification.CheckRaw(active.compute);
        ComputeVerification.CheckTexture(active.compute);
        ComputeVerification.CheckConstants(active.compute);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void DropReferences()
    {
        if (active.shaderRequest != null) { active.shaderRequest.Cancel(); Shaders.Release(active.shaderRequest.Result); }
        if (active.computeRequest != null) { active.computeRequest.Cancel(); ComputeShaders.Release(active.computeRequest.Result); }
        active.shaderRequest = null;
        active.computeRequest = null;
        active.shader = null;
        active.compute = null;
        if (active.material != null) UnityEngine.Object.DestroyImmediate(active.material);
        active.material = null;
        if (active.target != null) { active.target.Release(); UnityEngine.Object.DestroyImmediate(active.target); }
        active.target = null;
        if (active.image != null) UnityEngine.Object.DestroyImmediate(active.image);
        active.image = null;
        RenderTexture.active = active.previous;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Contains<T>(int instanceId) where T : UnityEngine.Object
    {
        foreach (T item in Resources.FindObjectsOfTypeAll<T>()) if (item.GetInstanceID() == instanceId) return true;
        return false;
    }

    private static void DestroyRemaining<T>(int instanceId) where T : UnityEngine.Object
    {
        foreach (T item in Resources.FindObjectsOfTypeAll<T>())
            if (item.GetInstanceID() == instanceId) UnityEngine.Object.DestroyImmediate(item);
    }

    private static string ReferencePath(string file)
    { return Path.Combine(Path.GetDirectoryName(Application.dataPath), "shader-reference", file); }

    private static void Require(bool condition, string message)
    { if (!condition) throw new Exception(message); }
}
