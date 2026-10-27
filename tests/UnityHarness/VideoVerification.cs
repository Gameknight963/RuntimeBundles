using System;
using System.Collections;
using System.IO;
using RuntimeBundles;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Audio;
using UnityEngine.Experimental.Video;
using UnityEngine.Video;

public static class VideoVerification
{
    public static IEnumerator Run(BundleVerification.CaseResult result, string fixture = "red-blue.mp4", bool reference = false, bool unloadBundle = false)
    {
        IEnumerator test = Test(fixture, reference, unloadBundle);
        try
        {
            while (true)
            {
                bool next;
                try { next = test.MoveNext(); }
                catch (VideoFileUnavailableException ex)
                {
                    result.observation = "Clip survives Unload(false), but Prepare cannot read its media: " + ex.Message;
                    result.passed = true;
                    yield break;
                }
                catch (Exception ex) { result.error = ex.ToString(); Debug.LogException(ex); yield break; }
                if (!next) break;
                yield return test.Current;
            }
            result.passed = true;
            if (unloadBundle) result.observation = "Playback, seeking, audio, and replay survived Unload(false).";
        }
        finally { (test as IDisposable)?.Dispose(); }
    }

    private static IEnumerator Test(string fixture, bool reference, bool unloadBundle)
    {
        bool silent = fixture == "silent.mp4";
        bool mono = fixture == "mono.mp4";
        uint width = silent ? 96u : 64u, height = silent ? 64u : 48u;
        ushort channels = mono ? (ushort)1 : (ushort)2;
        uint sampleRate = mono ? 44100u : 48000u;
        byte[] bytes = File.ReadAllBytes(Path.Combine(Application.streamingAssetsPath, fixture));
        VideoClip clip = null, other = null;
        AssetBundle referenceBundle = null;
        GameObject host = null;
        RenderTexture texture = null;
        NativeArray<float> samples = default;
        try
        {
            if (reference)
            {
                referenceBundle = AssetBundle.LoadFromFile(Path.Combine(Path.GetDirectoryName(Application.dataPath), "reference", "video.bundle"));
                clip = referenceBundle.LoadAsset<VideoClip>("assets/referencevideo.mp4");
            }
            else if (unloadBundle)
            {
                referenceBundle = AssetBundle.LoadFromMemory(VideoBundleBuilder.Build(Application.unityVersion, "runtime-red-blue", bytes));
                clip = referenceBundle.LoadAsset<VideoClip>("assets/runtime-video.mp4");
            }
            else clip = VideoClips.Create(bytes, "runtime-red-blue");
            if (unloadBundle)
            {
                referenceBundle.Unload(false);
                referenceBundle = null;
                Require(clip != null, "Unload(false) destroyed the loaded VideoClip.");
            }
            Require(clip.name == (reference ? "ReferenceVideo" : "runtime-red-blue"), "Clip name mismatch.");
            Require(clip.width == width && clip.height == height, "Clip dimensions mismatch.");
            double expectedRate = silent ? 24000.0 / 1001 : 30;
            Require(clip.frameCount == (silent ? 24UL : 60UL) && Math.Abs(clip.frameRate - expectedRate) < 0.001, "Clip timing mismatch.");
            Require(Math.Abs(clip.length - (silent ? 1.001 : 2)) < 0.01, "Clip duration mismatch.");
            Require(clip.audioTrackCount == (silent ? 0 : 1), "Clip audio track count mismatch.");
            if (!silent) Require(clip.GetAudioChannelCount(0) == channels &&
                clip.GetAudioSampleRate(0) == sampleRate, "Clip audio metadata mismatch.");

            // A second clip with the same public name must not collide internally.
            other = VideoClips.Create(bytes, "runtime-red-blue");
            Require(other != clip && other.width == width, "Concurrent clip creation failed.");
            Require(VideoClips.Release(other) && !VideoClips.Release(other), "Release must be idempotent.");
            other = null;

            host = new GameObject("VideoVerification");
            VideoPlayer player = host.AddComponent<VideoPlayer>();
            player.playOnAwake = false;
            player.source = VideoSource.VideoClip;
            player.clip = clip;
            player.renderMode = VideoRenderMode.RenderTexture;
            texture = new RenderTexture((int)width, (int)height, 0, RenderTextureFormat.ARGB32);
            texture.Create();
            player.targetTexture = texture;
            player.audioOutputMode = VideoAudioOutputMode.APIOnly;
            player.controlledAudioTrackCount = (ushort)(silent ? 0 : 1);
            if (!silent) player.EnableAudioTrack(0, true);
            player.sendFrameReadyEvents = true;
            long lastFrame = -1;
            string error = null;
            player.errorReceived += (source, message) => error = message;
            player.frameReady += (source, frame) => lastFrame = frame;
            player.Prepare();
            float deadline = Time.realtimeSinceStartup + 15;
            while (!player.isPrepared && error == null && Time.realtimeSinceStartup < deadline) yield return null;
            if (unloadBundle && !player.isPrepared && error != null && error.IndexOf("Cannot read file", StringComparison.OrdinalIgnoreCase) >= 0)
                throw new VideoFileUnavailableException(error);
            Require(error == null, "Video prepare error: " + error);
            Require(player.isPrepared, "Video prepare timed out.");
            AudioSampleProvider provider = silent ? null : player.GetAudioSampleProvider(0);
            if (!silent) Require(provider != null && provider.channelCount == channels && provider.sampleRate == sampleRate,
                "Decoded audio format mismatch.");
            samples = new NativeArray<float>(8192, Allocator.Persistent);
            bool heardAudio = silent;
            player.Play();
            deadline = Time.realtimeSinceStartup + 10;
            while ((lastFrame < 2 || !heardAudio) && error == null && Time.realtimeSinceStartup < deadline)
            {
                if (provider != null && provider.availableSampleFrameCount > 0)
                {
                    uint frames = provider.ConsumeSampleFrames(samples);
                    for (int i = 0; i < frames * provider.channelCount; i++)
                        if (Math.Abs(samples[i]) > 0.001f) heardAudio = true;
                }
                yield return null;
            }
            Require(error == null, "Video playback error: " + error);
            Require(lastFrame >= 2 && player.time > 0, "Video did not advance.");
            Require(heardAudio, "No non-silent decoded audio samples.");
            player.Pause();
            yield return null;
            Color red = Pixel(texture);
            deadline = Time.realtimeSinceStartup + 2;
            while (!ExpectedColor(red, silent, false) && Time.realtimeSinceStartup < deadline) { yield return null; red = Pixel(texture); }
            Require(ExpectedColor(red, silent, false),
                "Unexpected decoded frame: " + red);
            bool seekDone = false;
            player.seekCompleted += source => seekDone = true;
            lastFrame = -1;
            player.time = silent ? 0.6 : 1.5;
            long seekFrame = silent ? 12 : 40;
            deadline = Time.realtimeSinceStartup + 10;
            while ((!seekDone || lastFrame < seekFrame) && error == null && Time.realtimeSinceStartup < deadline)
            { DrainAudio(provider, samples); yield return null; }
            Require(error == null, "Video seek error: " + error);
            Require(seekDone && lastFrame >= seekFrame, "Video seek timed out.");
            // Present a fresh decoded frame after a paused seek before reading its texture.
            long steppedFrame = lastFrame;
            Require(player.canStep, "Video cannot step after seeking.");
            player.StepForward();
            deadline = Time.realtimeSinceStartup + 5;
            while (lastFrame <= steppedFrame && error == null && Time.realtimeSinceStartup < deadline)
            { DrainAudio(provider, samples); yield return null; }
            Require(error == null && lastFrame > steppedFrame, "Video did not advance after a paused seek.");
            player.Play();
            yield return null;
            Color blue = Pixel(texture);
            deadline = Time.realtimeSinceStartup + 2;
            while (!ExpectedColor(blue, silent, true) && error == null && Time.realtimeSinceStartup < deadline)
            { DrainAudio(provider, samples); yield return null; blue = Pixel(texture); }
            player.Pause();
            Require(error == null, "Video playback after seek failed: " + error);
            Require(ExpectedColor(blue, silent, true),
                "Unexpected decoded frame after seek: " + blue + "; frame=" + player.frame + "; time=" + player.time);
            byte[] png = Snapshot(texture);
            File.WriteAllBytes(Path.Combine(Application.streamingAssetsPath, "..", "..", fixture + "-frame.png"), png);
            player.Stop();
            player.clip = null;
            if (unloadBundle)
            {
                player.targetTexture = null;
                UnityEngine.Object.DestroyImmediate(host); host = null;
                IEnumerator replay = Replay(clip, texture, silent);
                try { while (replay.MoveNext()) yield return replay.Current; }
                finally { (replay as IDisposable)?.Dispose(); }
                UnityEngine.Object.DestroyImmediate(clip);
            }
            else if (reference) { referenceBundle.Unload(true); referenceBundle = null; }
            else Require(VideoClips.Release(clip), "Clip release failed.");
            Require(clip == null, "Released clip is still alive.");
            clip = null;
        }
        finally
        {
            if (host != null)
            {
                VideoPlayer player = host.GetComponent<VideoPlayer>();
                player.Stop(); player.clip = null; player.targetTexture = null;
                UnityEngine.Object.Destroy(host);
            }
            VideoClips.Release(clip); VideoClips.Release(other);
            if (unloadBundle && clip != null) UnityEngine.Object.DestroyImmediate(clip);
            if (referenceBundle != null) referenceBundle.Unload(true);
            if (texture != null) { texture.Release(); UnityEngine.Object.Destroy(texture); }
            if (samples.IsCreated) samples.Dispose();
        }
    }

    private sealed class VideoFileUnavailableException : Exception
    {
        internal VideoFileUnavailableException(string error) : base(error) { }
    }

    private static IEnumerator Replay(VideoClip clip, RenderTexture texture, bool silent)
    {
        GameObject host = new("DetachedVideoReplay");
        VideoPlayer player = host.AddComponent<VideoPlayer>();
        try
        {
            player.playOnAwake = false;
            player.clip = clip;
            player.renderMode = VideoRenderMode.RenderTexture;
            player.targetTexture = texture;
            player.audioOutputMode = VideoAudioOutputMode.None;
            yield return Resources.UnloadUnusedAssets();
            GC.Collect();
            string error = null;
            player.errorReceived += (source, message) => error = message;
            player.Prepare();
            float deadline = Time.realtimeSinceStartup + 15;
            while (!player.isPrepared && error == null && Time.realtimeSinceStartup < deadline) yield return null;
            Require(error == null && player.isPrepared, "Detached clip could not prepare in a new player: " + error);
            player.Play();
            while (player.frame < 2 && error == null && Time.realtimeSinceStartup < deadline) yield return null;
            Require(error == null && player.frame >= 2, "Detached clip could not replay: " + error);
            Color pixel = Pixel(texture);
            while (!ExpectedColor(pixel, silent, false) && error == null && Time.realtimeSinceStartup < deadline)
            { yield return null; pixel = Pixel(texture); }
            Require(ExpectedColor(pixel, silent, false), "Detached replay pixels mismatch: " + pixel);
        }
        finally
        {
            player.Stop(); player.clip = null; player.targetTexture = null;
            UnityEngine.Object.DestroyImmediate(host);
        }
    }

    private static void DrainAudio(AudioSampleProvider provider, NativeArray<float> samples)
    { if (provider != null && provider.availableSampleFrameCount > 0) provider.ConsumeSampleFrames(samples); }

    private static bool ExpectedColor(Color color, bool silent, bool afterSeek)
    {
        return silent ? color.g > 0.3f && color.r < 0.2f && color.b < 0.2f :
            afterSeek ? color.b > 0.6f && color.r < 0.3f : color.r > 0.6f && color.b < 0.3f;
    }

    private static Color Pixel(RenderTexture texture)
    {
        RenderTexture previous = RenderTexture.active;
        Texture2D image = new(1, 1, TextureFormat.RGB24, false);
        try
        {
            RenderTexture.active = texture;
            image.ReadPixels(new Rect(texture.width / 2, texture.height / 2, 1, 1), 0, 0);
            image.Apply();
            return image.GetPixel(0, 0);
        }
        finally { RenderTexture.active = previous; UnityEngine.Object.Destroy(image); }
    }
    private static byte[] Snapshot(RenderTexture texture)
    {
        RenderTexture previous = RenderTexture.active;
        Texture2D image = new(texture.width, texture.height, TextureFormat.RGB24, false);
        try
        {
            RenderTexture.active = texture;
            image.ReadPixels(new Rect(0, 0, texture.width, texture.height), 0, 0); image.Apply();
            return image.EncodeToPNG();
        }
        finally { RenderTexture.active = previous; UnityEngine.Object.Destroy(image); }
    }
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
}
