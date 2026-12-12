using System;
using System.Collections;
using System.IO;
using MelonLoader;
using RuntimeBundles;
using UnityEngine;
using UnityEngine.Video;
#if IL2CPP_INTEROP
using FloatArray = Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<float>;
#endif

[assembly: MelonInfo(typeof(VerificationMod), "RuntimeBundles verification", "1.0.0", "RuntimeBundles")]

public sealed class VerificationMod : MelonMod
{
    private const string Source = @"
float4 Vert(float4 p : POSITION) : SV_POSITION { return float4(p.xy * 2 - 1, 0, 1); }
float4 Frag() : SV_Target { return float4(0.2, 0.7, 0.4, 1); }
";
    private const string ComputeSource = @"
RWStructuredBuffer<float> _Values;
float _Bias;
[numthreads(8,1,1)] void CSMain(uint3 id : SV_DispatchThreadID) { _Values[id.x] = id.x * 2 + _Bias; }
";

    public override void OnLateInitializeMelon() { MelonCoroutines.Start(Verify()); }

    private static IEnumerator Verify()
    {
        yield return null;
        Report report = new() { unityVersion = Application.unityVersion, graphicsApi = SystemInfo.graphicsDeviceType.ToString() };
#if IL2CPP_INTEROP
        report.scriptingBackend = "IL2CPP";
#else
        report.scriptingBackend = "Mono";
#endif
        IEnumerator checks = VerifyAssets();
        try
        {
            while (true)
            {
                bool next;
                try { next = checks.MoveNext(); }
                catch (Exception error) { report.error = error.ToString(); MelonLogger.Error(report.error); break; }
                if (!next) { report.passed = true; break; }
                yield return checks.Current;
            }
        }
        finally { (checks as IDisposable)?.Dispose(); }
        string path = Path.Combine(Path.GetDirectoryName(Application.dataPath), "mod-result.json");
#if IL2CPP_INTEROP
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(report, new System.Text.Json.JsonSerializerOptions { IncludeFields = true }));
#else
        File.WriteAllText(path, JsonUtility.ToJson(report));
#endif
        Application.Quit(report.passed ? 0 : 1);
    }

    private static IEnumerator VerifyAssets()
    {
#if IL2CPP_INTEROP
        if (!typeof(UnityEngine.Object).IsSubclassOf(typeof(Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase)))
            throw new Exception("Unity objects are not using Il2CppInterop wrappers.");
#endif
        byte[] media = File.ReadAllBytes(Path.Combine(Application.streamingAssetsPath, "silent.mp4"));
        int baseline = CountBundles();
        AssetCreationRequest<Shader> shader = Shaders.CreateAsync(Source, "mod-shader");
        AssetCreationRequest<VideoClip> video = VideoClips.CreateAsync(media, "mod-video");
        AssetCreationRequest<ComputeShader> compute = ComputeShaders.CreateAsync(ComputeSource, "mod-compute");
        Material material = null;
        RenderTexture target = null;
        Texture2D image = null;
        RenderTexture previous = RenderTexture.active;
        try
        {
            yield return shader;
            yield return video;
            yield return compute;
            if (shader.Error != null) throw shader.Error;
            if (video.Error != null) throw video.Error;
            if (compute.Error != null) throw compute.Error;
            int loaded = CountBundles();
            if (loaded != baseline + 1) throw new Exception("Async shader bundle count: expected " + (baseline + 1) + ", got " + loaded + ". Only the VideoClip bundle should remain.");
            CheckCompute(compute.Result);
            if (video.Result.width != 96 || video.Result.frameCount != 24) throw new Exception("Mod VideoClip metadata mismatch.");
            material = new Material(shader.Result);
            target = new RenderTexture(16, 16, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            target.Create();
            Graphics.Blit(Texture2D.whiteTexture, target, material);
            RenderTexture.active = target;
            image = new Texture2D(16, 16, TextureFormat.RGB24, false, true);
            image.ReadPixels(new Rect(0, 0, 16, 16), 0, 0); image.Apply();
            Color pixel = image.GetPixel(8, 8);
            if (Math.Abs(pixel.r - 0.2f) > 0.02f || Math.Abs(pixel.g - 0.7f) > 0.02f || Math.Abs(pixel.b - 0.4f) > 0.02f)
                throw new Exception("Mod Shader rendered " + pixel);
            IEnumerator playback = CheckVideo(video.Result);
            try { while (playback.MoveNext()) yield return playback.Current; }
            finally { (playback as IDisposable)?.Dispose(); }
            IEnumerator cancellation = CheckCancellation();
            try { while (cancellation.MoveNext()) yield return cancellation.Current; }
            finally { (cancellation as IDisposable)?.Dispose(); }
            IEnumerator shaderLab = CheckShaderLab();
            try { while (shaderLab.MoveNext()) yield return shaderLab.Current; }
            finally { (shaderLab as IDisposable)?.Dispose(); }
            CheckSynchronous(media);
            Shader materialShader = material.shader;
            UnityEngine.Object.DestroyImmediate(material); material = null;
            if (!Shaders.Release(materialShader) || !VideoClips.Release(video.Result) || !ComputeShaders.Release(compute.Result)) throw new Exception("Mod asset release failed.");
            if (shader.Result != null || compute.Result != null || Shaders.Release(materialShader) || ComputeShaders.Release(compute.Result))
                throw new Exception("Released mod shaders are still alive or were released twice.");
            if (CountBundles() != baseline) throw new Exception("Mod asset release leaked a bundle.");
        }
        finally
        {
            RenderTexture.active = previous;
            if (material != null) UnityEngine.Object.DestroyImmediate(material);
            Shaders.Release(shader.Result); VideoClips.Release(video.Result); ComputeShaders.Release(compute.Result);
            shader.Cancel(); video.Cancel(); compute.Cancel();
            if (target != null) { target.Release(); UnityEngine.Object.DestroyImmediate(target); }
            if (image != null) UnityEngine.Object.DestroyImmediate(image);
        }
    }

    private static IEnumerator CheckVideo(VideoClip clip)
    {
        GameObject host = new("ModVideo");
        RenderTexture target = new(96, 64, 0, RenderTextureFormat.ARGB32);
        Texture2D image = new(1, 1, TextureFormat.RGB24, false);
        RenderTexture previous = RenderTexture.active;
        VideoPlayer player = null;
        try
        {
            target.Create();
            player = host.AddComponent<VideoPlayer>();
            player.playOnAwake = false; player.clip = clip;
            player.renderMode = VideoRenderMode.RenderTexture; player.targetTexture = target;
            player.audioOutputMode = VideoAudioOutputMode.None;
            player.Prepare();
            float deadline = Time.realtimeSinceStartup + 15;
            while (!player.isPrepared && Time.realtimeSinceStartup < deadline) yield return null;
            if (!player.isPrepared) throw new Exception("Mod video preparation timed out.");
            player.Play();
            while (player.frame < 2 && Time.realtimeSinceStartup < deadline) yield return null;
            if (player.frame < 2) throw new Exception("Mod video did not decode frames.");
            player.time = 0.6;
            while (player.frame < 12 && Time.realtimeSinceStartup < deadline) yield return null;
            if (player.frame < 12 || player.time < 0.5) throw new Exception("Mod video seek failed.");
            Color pixel = Color.black;
            while (Time.realtimeSinceStartup < deadline)
            {
                RenderTexture.active = target;
                image.ReadPixels(new Rect(48, 32, 1, 1), 0, 0); image.Apply();
                pixel = image.GetPixel(0, 0);
                if (pixel.g > 0.3f && pixel.r < 0.2f && pixel.b < 0.2f) break;
                yield return null;
            }
            if (pixel.g < 0.3f || pixel.r > 0.2f || pixel.b > 0.2f) throw new Exception("Mod video pixels mismatch: " + pixel);
        }
        finally
        {
            if (player != null) { player.Stop(); player.clip = null; player.targetTexture = null; }
            RenderTexture.active = previous;
            UnityEngine.Object.DestroyImmediate(host);
            target.Release(); UnityEngine.Object.DestroyImmediate(target); UnityEngine.Object.DestroyImmediate(image);
        }
    }

    private static IEnumerator CheckCancellation()
    {
        AssetCreationRequest<Shader> request = Shaders.CreateAsync(Source, "canceled-mod-shader");
        System.Reflection.FieldInfo loading = typeof(AssetCreationRequest<Shader>).GetField("loading", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        float deadline = Time.realtimeSinceStartup + 15;
        try
        {
            while (Time.realtimeSinceStartup < deadline)
            {
                _ = request.keepWaiting;
                if (loading.GetValue(request) != null) break;
                if (request.IsDone) throw new Exception("Cancellation check did not reach a pending native load.");
                yield return null;
            }
            request.Cancel();
            while (!request.IsCanceled && Time.realtimeSinceStartup < deadline) yield return null;
            if (!request.IsCanceled || request.Result != null) throw new Exception("Native completion callback did not clean up cancellation.");
        }
        finally { request.Cancel(); Shaders.Release(request.Result); }
    }

    private static void CheckSynchronous(byte[] media)
    {
        int baseline = CountBundles();
        Shader shader = null;
        ComputeShader compute = null;
        VideoClip video = null;
        try
        {
            shader = Shaders.Create(Source, "sync-mod-shader");
            compute = ComputeShaders.Create(ComputeSource, "sync-mod-compute");
            video = VideoClips.Create(media, "sync-mod-video");
            if (CountBundles() != baseline + 1) throw new Exception("Synchronous shaders retained their bundles.");
            if (!shader.isSupported || video.width != 96) throw new Exception("Synchronous mod asset mismatch.");
            CheckCompute(compute);
        }
        finally { Shaders.Release(shader); ComputeShaders.Release(compute); VideoClips.Release(video); }
    }

    private static int CountBundles()
    {
#if IL2CPP_INTEROP
        return AssetBundle.GetAllLoadedAssetBundles_Native().Length;
#else
        int count = 0;
        foreach (AssetBundle bundle in AssetBundle.GetAllLoadedAssetBundles()) count++;
        return count;
#endif
    }

    private static IEnumerator CheckShaderLab()
    {
        int baseline = CountBundles();
        AssetCreationRequest<Shader> request = Shaders.CreateFromFileAsync(Path.Combine(Application.streamingAssetsPath, "ShaderLabReference.shader"));
        Shader cg = null;
        Material material = null;
        RenderTexture target = null;
        Texture2D image = null;
        RenderTexture previous = RenderTexture.active;
        try
        {
            yield return request;
            if (request.Error != null) throw request.Error;
            if (request.Result.renderQueue != 3010) throw new Exception("Mod ShaderLab queue mismatch.");
            material = new Material(request.Result);
            if (material.passCount != 3 || material.FindPass("read-stencil") != 2) throw new Exception("Mod ShaderLab passes mismatch.");
            material.EnableKeyword("BLUE"); material.EnableKeyword("EXTRA");
            target = new RenderTexture(16, 16, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            target.Create();
            image = new Texture2D(16, 16, TextureFormat.RGB24, false, true);
            CheckShaderLabPixel(material, target, image, new Color(0.05f, 0.1f, 0.45f));
            UnityEngine.Object.DestroyImmediate(material); material = null;
            cg = Shaders.CreateFromFile(Path.Combine(Application.streamingAssetsPath, "ShaderLabCg.shader"), new ShaderLabOptions
            {
                IncludeDirectories = new[] { Path.Combine(Application.streamingAssetsPath, "CGIncludes") }
            });
            material = new Material(cg);
            CheckShaderLabPixel(material, target, image, new Color(0.2f, 0.7f, 0.4f));
            if (CountBundles() != baseline) throw new Exception("Mod ShaderLab creation retained a bundle.");
        }
        finally
        {
            RenderTexture.active = previous;
            if (material != null) UnityEngine.Object.DestroyImmediate(material);
            Shaders.Release(cg); Shaders.Release(request.Result); request.Cancel();
            if (target != null) { target.Release(); UnityEngine.Object.DestroyImmediate(target); }
            if (image != null) UnityEngine.Object.DestroyImmediate(image);
        }
    }

    private static void CheckShaderLabPixel(Material material, RenderTexture target, Texture2D image, Color expected)
    {
        Graphics.Blit(Texture2D.whiteTexture, target, material, 0);
        RenderTexture.active = target;
        image.ReadPixels(new Rect(0, 0, 16, 16), 0, 0); image.Apply();
        Color pixel = image.GetPixel(8, 8);
        if (Math.Abs(pixel.r - expected.r) > 0.02f || Math.Abs(pixel.g - expected.g) > 0.02f || Math.Abs(pixel.b - expected.b) > 0.02f)
            throw new Exception("Mod ShaderLab rendered " + pixel + "; expected " + expected);
    }

    private static void CheckCompute(ComputeShader shader)
    {
        int kernel = shader.FindKernel("CSMain");
        ComputeBuffer output = new(16, sizeof(float));
        try
        {
            shader.SetBuffer(kernel, "_Values", output);
            shader.SetFloat("_Bias", 0.75f);
            shader.Dispatch(kernel, 2, 1, 1);
#if IL2CPP_INTEROP
            FloatArray values = new float[16];
            output.GetData(values.Cast<Il2CppSystem.Array>());
#else
            float[] values = new float[16];
            output.GetData(values);
#endif
            for (int i = 0; i < values.Length; i++)
                if (Math.Abs(values[i] - (i * 2 + 0.75f)) > 0.001f) throw new Exception("Mod compute result mismatch at " + i);
        }
        finally { output.Dispose(); }
    }

    [Serializable] private sealed class Report
    {
        public bool passed;
        public string error;
        public string unityVersion;
        public string scriptingBackend;
        public string graphicsApi;
    }
}
