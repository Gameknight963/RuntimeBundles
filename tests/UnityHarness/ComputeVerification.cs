using System;
using System.Collections;
using System.IO;
using System.Threading;
using RuntimeBundles;
using UnityEngine;

public static class ComputeVerification
{
    public const string Source = @"
RWStructuredBuffer<float> _Output;
StructuredBuffer<float> _Input;
float _Bias;
Texture2D<float4> _Source : register(t2);
SamplerState sampler_Source : register(s1);
RWTexture2D<float4> _Target : register(u3);
ByteAddressBuffer _RawInput : register(t4);
RWByteAddressBuffer _RawOutput : register(u1);
float4 _Values[2];
int _Integer;
float4x4 _Transform;
[numthreads(8,1,1)] void Fill(uint3 id : SV_DispatchThreadID) {
    float value = id.x + _Bias;
#ifdef DOUBLE
    value *= 2;
#endif
#ifdef TRIPLE
    value *= 3;
#endif
    _Output[id.x] = value;
}
[numthreads(4,2,1)] void Scale(uint3 id : SV_DispatchThreadID) {
    _Output[id.x + id.y * 8] = _Input[id.x + id.y * 8] * _Bias;
}
[numthreads(4,4,1)] void CopyTexture(uint3 id : SV_DispatchThreadID) {
    _Target[id.xy] = _Source.SampleLevel(sampler_Source, (id.xy + 0.5) / 8, 0) * _Bias;
}
[numthreads(8,1,1)] void CopyRaw(uint3 id : SV_DispatchThreadID) {
    _RawOutput.Store(id.x * 4, _RawInput.Load(id.x * 4) + 7);
}
[numthreads(1,1,1)] void Constants(uint3 id : SV_DispatchThreadID) {
    _Output[id.x] = mul(_Transform, _Values[1]).x + _Bias + _Integer;
}
";

    public static void Run(BundleVerification.CaseResult result, bool reference)
    {
        ComputeShader shader = null, other = null;
        AssetBundle bundle = null;
        try
        {
            ComputeShaderDefinition definition = new() { Source = Source, Kernels = new[] { "Fill", "Scale", "CopyTexture", "CopyRaw", "Constants" }, Keywords = new[] { "TRIPLE", "DOUBLE" } };
            if (reference)
            {
                bundle = AssetBundle.LoadFromFile(Path.Combine(Path.GetDirectoryName(Application.dataPath), "shader-reference", "compute.bundle"));
                shader = bundle.LoadAsset<ComputeShader>("assets/computereference.compute");
            }
            else
            {
                byte[] bytes = ComputeShaderBundleBuilder.Build(Application.unityVersion, "compute-test", definition);
                File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(Application.dataPath), "generated", "compute.bundle"), bytes);
                result.bundleBytes = bytes.Length;
                shader = ComputeShaders.Create(definition, "compute-test");
            }
            if (shader == null || shader.name != (reference ? "ComputeReference" : "compute-test")) throw new Exception("ComputeShader metadata mismatch.");
            CheckFill(shader, 0.25f, 1);
            shader.EnableKeyword("DOUBLE");
            CheckFill(shader, 0.75f, 2);
            shader.EnableKeyword("TRIPLE");
            CheckFill(shader, 1.25f, 6);
            shader.DisableKeyword("DOUBLE");
            CheckFill(shader, 1.5f, 3);
            shader.DisableKeyword("TRIPLE");
            CheckScale(shader);
            CheckRaw(shader);
            CheckTexture(shader);
            CheckConstants(shader);
            if (!reference)
            {
                other = ComputeShaders.Create(Source, "compute-test", "Fill");
                if (other == shader) throw new Exception("Concurrent compute shaders share an instance.");
                CheckFill(other, 3, 1);
                if (!ComputeShaders.Release(shader) || ComputeShaders.Release(shader) || shader != null) throw new Exception("ComputeShader release failed.");
                shader = null;
                CheckFill(other, 4, 1);
            }
            result.passed = true;
        }
        catch (Exception ex) { result.error = ex.ToString(); Debug.LogException(ex); }
        finally
        {
            ComputeShaders.Release(shader); ComputeShaders.Release(other);
            if (bundle != null) bundle.Unload(true);
        }
    }

    public static IEnumerator RunAsync(BundleVerification.CaseResult result)
    {
        AssetCreationRequest<ComputeShader> request = ComputeShaders.CreateAsync(Source, kernel: "Fill");
        yield return request;
        try
        {
            if (request.Error != null) throw request.Error;
            CheckFill(request.Result, 2, 1);
        }
        catch (Exception ex) { result.error = ex.ToString(); }
        finally { ComputeShaders.Release(request.Result); }
        if (result.error != null) yield break;
        AssetCreationRequest<ComputeShader> invalid = ComputeShaders.CreateAsync("invalid HLSL");
        yield return invalid;
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        AssetCreationRequest<ComputeShader> canceled = ComputeShaders.CreateAsync(Source, kernel: "Fill", cancellation: cancellation.Token);
        yield return canceled;
        result.passed = invalid.Error is ShaderCompilationException && canceled.IsCanceled && canceled.Result == null;
        if (!result.passed) result.error = "Asynchronous compute errors or cancellation failed.";
    }

    public static void CheckFill(ComputeShader shader, float bias, float multiplier)
    {
        if (!shader.HasKernel("Fill")) throw new Exception("Missing Fill kernel.");
        int kernel = shader.FindKernel("Fill");
        shader.GetKernelThreadGroupSizes(kernel, out uint x, out uint y, out uint z);
        if (x != 8 || y != 1 || z != 1 || !shader.IsSupported(kernel)) throw new Exception("Fill kernel metadata mismatch.");
        using ComputeBuffer output = new(32, sizeof(float));
        shader.SetBuffer(kernel, "_Output", output);
        shader.SetFloat("_Bias", bias);
        shader.Dispatch(kernel, 4, 1, 1);
        float[] values = new float[32]; output.GetData(values);
        for (int i = 0; i < values.Length; i++)
            if (Math.Abs(values[i] - (i + bias) * multiplier) > 0.001f) throw new Exception("Fill output at " + i + ": " + values[i]);
    }

    internal static void CheckScale(ComputeShader shader)
    {
        int kernel = shader.FindKernel("Scale");
        shader.GetKernelThreadGroupSizes(kernel, out uint x, out uint y, out uint z);
        if (x != 4 || y != 2 || z != 1) throw new Exception("Scale thread-group size mismatch.");
        using ComputeBuffer input = new(32, sizeof(float));
        using ComputeBuffer output = new(32, sizeof(float));
        float[] values = new float[32];
        for (int i = 0; i < values.Length; i++) values[i] = i * 3;
        input.SetData(values);
        shader.SetBuffer(kernel, "_Input", input); shader.SetBuffer(kernel, "_Output", output);
        shader.SetFloat("_Bias", 0.5f);
        shader.Dispatch(kernel, 2, 2, 1);
        output.GetData(values);
        for (int i = 0; i < values.Length; i++)
            if (Math.Abs(values[i] - i * 1.5f) > 0.001f) throw new Exception("Scale output at " + i + ": " + values[i]);
    }

    internal static void CheckRaw(ComputeShader shader)
    {
        int kernel = shader.FindKernel("CopyRaw");
        using ComputeBuffer input = new(16, sizeof(uint), ComputeBufferType.Raw);
        using ComputeBuffer output = new(16, sizeof(uint), ComputeBufferType.Raw);
        uint[] values = new uint[16];
        for (int i = 0; i < values.Length; i++) values[i] = (uint)(i * 10);
        input.SetData(values);
        shader.SetBuffer(kernel, "_RawInput", input); shader.SetBuffer(kernel, "_RawOutput", output);
        shader.Dispatch(kernel, 2, 1, 1); output.GetData(values);
        for (int i = 0; i < values.Length; i++)
            if (values[i] != i * 10 + 7) throw new Exception("Raw output at " + i + ": " + values[i]);
    }

    internal static void CheckConstants(ComputeShader shader)
    {
        int kernel = shader.FindKernel("Constants");
        using ComputeBuffer output = new(1, sizeof(float));
        shader.SetBuffer(kernel, "_Output", output);
        shader.SetVectorArray("_Values", new[] { Vector4.zero, new Vector4(2, 3, 4, 1) });
        shader.SetInt("_Integer", 5);
        shader.SetMatrix("_Transform", Matrix4x4.Scale(new Vector3(3, 1, 1)));
        shader.SetFloat("_Bias", 0.25f);
        shader.Dispatch(kernel, 1, 1, 1);
        float[] values = new float[1]; output.GetData(values);
        if (Math.Abs(values[0] - 11.25f) > 0.001f) throw new Exception("Compute array, integer, or matrix constant mismatch: " + values[0]);
    }

    internal static void CheckTexture(ComputeShader shader)
    {
        Texture2D input = new(8, 8, TextureFormat.RGBAFloat, false, true);
        Texture2D image = new(8, 8, TextureFormat.RGBAFloat, false, true);
        RenderTexture target = new(8, 8, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear) { enableRandomWrite = true };
        RenderTexture previous = RenderTexture.active;
        try
        {
            Color[] colors = new Color[64];
            for (int i = 0; i < colors.Length; i++) colors[i] = new Color(0.2f, 0.7f, 0.4f, 1);
            input.SetPixels(colors); input.Apply(); target.Create();
            int kernel = shader.FindKernel("CopyTexture");
            shader.SetTexture(kernel, "_Source", input); shader.SetTexture(kernel, "_Target", target);
            shader.SetFloat("_Bias", 0.5f); shader.Dispatch(kernel, 2, 2, 1);
            RenderTexture.active = target;
            image.ReadPixels(new Rect(0, 0, 8, 8), 0, 0); image.Apply();
            foreach (Color pixel in image.GetPixels())
                if (Math.Abs(pixel.r - 0.1f) > 0.001f || Math.Abs(pixel.g - 0.35f) > 0.001f || Math.Abs(pixel.b - 0.2f) > 0.001f || Math.Abs(pixel.a - 0.5f) > 0.001f)
                    throw new Exception("Compute texture output: " + pixel);
        }
        finally
        {
            RenderTexture.active = previous;
            target.Release(); UnityEngine.Object.DestroyImmediate(target);
            UnityEngine.Object.DestroyImmediate(input); UnityEngine.Object.DestroyImmediate(image);
        }
    }
}
