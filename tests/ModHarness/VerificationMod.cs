using System;
using System.Collections;
using System.IO;
using MelonLoader;
using RuntimeBundles;
using UnityEngine;
using UnityEngine.Video;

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
        string report = Path.Combine(Path.GetDirectoryName(Application.dataPath), "mod-result.json");
        AssetCreationRequest<Shader> shader = Shaders.CreateAsync(Source, "mod-shader");
        AssetCreationRequest<VideoClip> video = VideoClips.CreateAsync(File.ReadAllBytes(Path.Combine(Application.streamingAssetsPath, "silent.mp4")), "mod-video");
        AssetCreationRequest<ComputeShader> compute = ComputeShaders.CreateAsync(ComputeSource, "mod-compute");
        yield return shader;
        yield return video;
        yield return compute;
        Material material = null;
        RenderTexture target = null;
        Texture2D image = null;
        RenderTexture previous = RenderTexture.active;
        bool passed = false;
        string error = "";
        try
        {
            if (shader.Error != null) throw shader.Error;
            if (video.Error != null) throw video.Error;
            if (compute.Error != null) throw compute.Error;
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
            UnityEngine.Object.DestroyImmediate(material); material = null;
            if (!Shaders.Release(shader.Result) || !VideoClips.Release(video.Result) || !ComputeShaders.Release(compute.Result)) throw new Exception("Mod asset release failed.");
            passed = true;
        }
        catch (Exception ex) { error = ex.ToString(); MelonLogger.Error(error); }
        finally
        {
            RenderTexture.active = previous;
            if (material != null) UnityEngine.Object.DestroyImmediate(material);
            Shaders.Release(shader.Result); VideoClips.Release(video.Result);
            ComputeShaders.Release(compute.Result);
            if (target != null) { target.Release(); UnityEngine.Object.DestroyImmediate(target); }
            if (image != null) UnityEngine.Object.DestroyImmediate(image);
        }
        File.WriteAllText(report, JsonUtility.ToJson(new Report { passed = passed, error = error, unityVersion = Application.unityVersion }));
        Application.Quit(passed ? 0 : 1);
    }

    private static void CheckCompute(ComputeShader shader)
    {
        int kernel = shader.FindKernel("CSMain");
        using ComputeBuffer output = new(16, sizeof(float));
        shader.SetBuffer(kernel, "_Values", output);
        shader.SetFloat("_Bias", 0.75f);
        shader.Dispatch(kernel, 2, 1, 1);
        float[] values = new float[16]; output.GetData(values);
        for (int i = 0; i < values.Length; i++)
            if (Math.Abs(values[i] - (i * 2 + 0.75f)) > 0.001f) throw new Exception("Mod compute result mismatch at " + i);
    }

    [Serializable] private sealed class Report
    {
        public bool passed;
        public string error;
        public string unityVersion;
    }
}
