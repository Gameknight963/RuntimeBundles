using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Threading;
using RuntimeBundles;
using UnityEngine;
using UnityEngine.Video;

public static class AsyncVerification
{
    public static IEnumerator Run(BundleVerification.CaseResult result)
    {
        int baseline = AssetBundle.GetAllLoadedAssetBundles().Count();
        AssetCreationRequest<Shader> shader = Shaders.CreateAsync(ShaderVerification.Source);
        byte[] videoBytes = File.ReadAllBytes(Path.Combine(Application.streamingAssetsPath, "silent.mp4"));
        AssetCreationRequest<VideoClip> video = VideoClips.CreateAsync(videoBytes);
        yield return shader;
        yield return video;
        try
        {
            if (shader.Error != null) throw shader.Error;
            if (video.Error != null) throw video.Error;
            if (shader.Result == null || !shader.Result.isSupported || video.Result == null || video.Result.width != 96)
                throw new Exception("Asynchronous creation returned incorrect assets.");
        }
        catch (Exception ex) { result.error = ex.ToString(); }
        finally { Shaders.Release(shader.Result); VideoClips.Release(video.Result); }
        if (result.error != null) yield break;
        AssetCreationRequest<Shader> invalid = Shaders.CreateAsync("invalid hlsl");
        yield return invalid;
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        AssetCreationRequest<VideoClip> canceled = VideoClips.CreateAsync(videoBytes, cancellation: cancellation.Token);
        yield return canceled;
        using CancellationTokenSource duringLoad = new();
        AssetCreationRequest<Shader> pending = Shaders.CreateAsync(ShaderVerification.Source, cancellation: duringLoad.Token);
        yield return null;
        _ = pending.keepWaiting;
        duringLoad.Cancel();
        yield return pending;
        result.passed = invalid.IsDone && invalid.Result == null && invalid.Error is ShaderCompilationException &&
            canceled.IsCanceled && canceled.Result == null && canceled.Error is OperationCanceledException &&
            pending.IsCanceled && pending.Result == null;
        if (!result.passed) result.error = "Error propagation or cancellation failed.";
        if (!result.passed) yield break;
        for (int i = 0; i < 8; i++)
        {
            AssetCreationRequest<VideoClip> repeated = VideoClips.CreateAsync(videoBytes, "repeated");
            while (!repeated.IsDone) yield return null;
            if (repeated.Error != null) { result.passed = false; result.error = repeated.Error.ToString(); yield break; }
            VideoClips.Release(repeated.Result);
        }
        byte[] large = new byte[videoBytes.Length + 16 * 1024 * 1024];
        Buffer.BlockCopy(videoBytes, 0, large, 0, videoBytes.Length);
        // A legal MP4 padding box exercises large resource entries without storing a large fixture.
        int offset = videoBytes.Length;
        large[offset] = 1;
        large[offset + 4] = (byte)'f'; large[offset + 5] = (byte)'r'; large[offset + 6] = (byte)'e'; large[offset + 7] = (byte)'e';
        AssetCreationRequest<VideoClip> big = VideoClips.CreateAsync(large, "large-video");
        yield return big;
        if (big.Error != null) { result.passed = false; result.error = big.Error.ToString(); yield break; }
        GameObject host = new("LargeVideo");
        try
        {
            VideoPlayer player = host.AddComponent<VideoPlayer>();
            player.playOnAwake = false;
            player.clip = big.Result;
            player.renderMode = VideoRenderMode.APIOnly;
            player.audioOutputMode = VideoAudioOutputMode.None;
            player.Play();
            float deadline = Time.realtimeSinceStartup + 15;
            while (player.frame < 2 && Time.realtimeSinceStartup < deadline) yield return null;
            result.passed = player.frame >= 2;
            if (!result.passed) result.error = "Large VideoClip did not decode frames.";
            player.Stop(); player.clip = null;
        }
        finally { UnityEngine.Object.DestroyImmediate(host); VideoClips.Release(big.Result); }
        if (AssetBundle.GetAllLoadedAssetBundles().Count() != baseline)
        { result.passed = false; result.error = "AssetBundle leaked after repeated creation, cancellation, or release."; }
    }
}
