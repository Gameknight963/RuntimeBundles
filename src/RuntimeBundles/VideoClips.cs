using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.Video;

namespace RuntimeBundles
{
    public static class VideoClips
    {
        private static readonly Dictionary<VideoClip, AssetBundle> bundles = new();

        /// <summary>Create a VideoClip on Unity's main thread. Call Release when finished using it.</summary>
        public static VideoClip Create(byte[] encodedVideo, string name = "runtime-video")
        {
            if (Application.platform != RuntimePlatform.WindowsPlayer && Application.platform != RuntimePlatform.WindowsEditor)
                throw new PlatformNotSupportedException("Runtime VideoClip creation has only been implemented for Windows.");
            byte[] bytes = VideoBundleBuilder.Build(Application.unityVersion, name, encodedVideo);
            AssetBundle bundle = AssetBundle.LoadFromMemory(bytes);
            if (bundle == null) throw new InvalidOperationException("Unity rejected the generated VideoClip bundle.");
            try
            {
                VideoClip clip = bundle.LoadAsset<VideoClip>(VideoBundleBuilder.Address);
                if (clip == null) throw new InvalidOperationException("Unity could not deserialize the generated VideoClip.");
                bundles.Add(clip, bundle);
                return clip;
            }
            catch { bundle.Unload(true); throw; }
        }

        public static AssetCreationRequest<VideoClip> CreateAsync(byte[] encodedVideo, string name = "runtime-video", CancellationToken cancellation = default)
        {
            if (Application.platform != RuntimePlatform.WindowsPlayer && Application.platform != RuntimePlatform.WindowsEditor)
                throw new PlatformNotSupportedException("Runtime VideoClip creation has only been implemented for Windows.");
            if (encodedVideo == null) throw new ArgumentNullException(nameof(encodedVideo));
            string version = Application.unityVersion;
            byte[] snapshot = (byte[])encodedVideo.Clone();
            return new AssetCreationRequest<VideoClip>(() => VideoBundleBuilder.Build(version, name, snapshot),
                VideoBundleBuilder.Address, Retain, cancellation);
        }

        private static void Retain(VideoClip clip, AssetBundle bundle) { bundles.Add(clip, bundle); }

        /// <summary>Unload the clip and its media. Stop players using the clip before calling this.</summary>
        public static bool Release(VideoClip clip)
        {
            if (ReferenceEquals(clip, null) || !bundles.TryGetValue(clip, out AssetBundle bundle)) return false;
            bundles.Remove(clip);
            bundle.Unload(true);
            return true;
        }
    }
}
