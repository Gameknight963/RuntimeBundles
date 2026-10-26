using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using RuntimeBundles;
using UnityEngine;
using UnityEngine.Video;

public static class StabilityVerification
{
    public static IEnumerator Run(BundleVerification.CaseResult result)
    {
        IEnumerator test = Test();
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
            result.passed = true;
        }
        finally { (test as IDisposable)?.Dispose(); }
    }

    private static IEnumerator Test()
    {
        int baseline = AssetBundle.GetAllLoadedAssetBundles().Count();
        ShaderDefinition definition = new() { Passes = new[] { new ShaderPass { Source = ShaderVerification.Source } } };
        ComputeShaderDefinition computeDefinition = new() { Source = ComputeVerification.Source, Kernels = new[] { "Fill" } };
        byte[] bytes = File.ReadAllBytes(Path.Combine(Application.streamingAssetsPath, "silent.mp4"));
        AssetCreationRequest<Shader> snapshot = Shaders.CreateAsync(definition);
        AssetCreationRequest<ComputeShader> computeSnapshot = ComputeShaders.CreateAsync(computeDefinition);
        AssetCreationRequest<VideoClip> videoSnapshot = VideoClips.CreateAsync(bytes);
        definition.Passes[0].Source = "invalid HLSL";
        computeDefinition.Source = "invalid HLSL"; computeDefinition.Kernels[0] = "Missing";
        Array.Clear(bytes, 0, bytes.Length);
        yield return snapshot;
        yield return computeSnapshot;
        yield return videoSnapshot;
        try
        {
            if (snapshot.Error != null) throw snapshot.Error;
            if (computeSnapshot.Error != null) throw computeSnapshot.Error;
            if (videoSnapshot.Error != null) throw videoSnapshot.Error;
            ComputeVerification.CheckFill(computeSnapshot.Result, 3, 1);
            if (videoSnapshot.Result.width != 96) throw new Exception("Async video did not preserve its input.");
        }
        finally { Shaders.Release(snapshot.Result); ComputeShaders.Release(computeSnapshot.Result); VideoClips.Release(videoSnapshot.Result); }

        List<AssetCreationRequest<ComputeShader>> requests = new();
        for (int i = 0; i < 12; i++) requests.Add(ComputeShaders.CreateAsync(ComputeVerification.Source, "parallel-compute", "Fill"));
        try
        {
            foreach (AssetCreationRequest<ComputeShader> request in requests) yield return request;
            HashSet<int> instances = new();
            for (int i = 0; i < requests.Count; i++)
            {
                AssetCreationRequest<ComputeShader> request = requests[i];
                if (request.Error != null) throw request.Error;
                if (!instances.Add(request.Result.GetInstanceID())) throw new Exception("Concurrent requests share a ComputeShader.");
                ComputeVerification.CheckFill(request.Result, i, 1);
            }
        }
        finally { foreach (AssetCreationRequest<ComputeShader> request in requests) ComputeShaders.Release(request.Result); }

        // Stop polling after native loading starts, as when a mod stops its coroutine.
        AssetCreationRequest<Shader> canceled = Shaders.CreateAsync(ShaderVerification.Source);
        FieldInfo loadingField = typeof(AssetCreationRequest<Shader>).GetField("loading", BindingFlags.NonPublic | BindingFlags.Instance);
        float deadline = Time.realtimeSinceStartup + 15;
        while (Time.realtimeSinceStartup < deadline)
        {
            _ = canceled.keepWaiting;
            if (loadingField.GetValue(canceled) != null) break;
            if (canceled.IsDone) { Shaders.Release(canceled.Result); throw new Exception("Cancellation test completed before reaching a pending native load."); }
            yield return null;
        }
        canceled.Cancel();
        while (!canceled.IsCanceled && Time.realtimeSinceStartup < deadline) yield return null;
        if (!canceled.IsCanceled || canceled.Result != null) { Shaders.Release(canceled.Result); throw new Exception("Native cancellation required continued polling."); }

        AssetCreationRequest<ComputeShader> threadCheck = ComputeShaders.CreateAsync(ComputeVerification.Source, kernel: "Fill");
        Task<bool> rejected = Task.Run(() => PollOnWorker(threadCheck));
        while (!rejected.IsCompleted) yield return null;
        try
        {
            if (!rejected.Result) throw new Exception("Background polling was not rejected.");
            yield return threadCheck;
            if (threadCheck.Error != null) throw threadCheck.Error;
        }
        finally { ComputeShaders.Release(threadCheck.Result); }
        yield return null;
        if (AssetBundle.GetAllLoadedAssetBundles().Count() != baseline) throw new Exception("AssetBundle leaked during stability tests.");
    }

    private static bool PollOnWorker(AssetCreationRequest<ComputeShader> request)
    {
        try { _ = request.IsDone; return false; }
        catch (InvalidOperationException) { return true; }
    }
}
