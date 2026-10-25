using System;

namespace RuntimeBundles
{
    public static class VideoBundleBuilder
    {
        internal const string Address = "assets/runtime-video.mp4";

        public static byte[] Build(string unityVersion, string name, byte[] encodedVideo)
        {
            if (string.IsNullOrWhiteSpace(unityVersion)) throw new ArgumentException("Unity version is required.", nameof(unityVersion));
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("A clip name is required.", nameof(name));
            var info = Mp4VideoInfo.Read(encodedVideo);
            string internalName = "CAB-" + Guid.NewGuid().ToString("N");
            string resourceName = internalName + ".resource";
            byte[] clip = BundleWriter.Data(w =>
            {
                BundleWriter.String(w, name);
                BundleWriter.String(w, name + ".mp4");
                w.Write(info.Width); w.Write(info.Height); w.Write(info.Width); w.Write(info.Height);
                w.Write(info.PixelAspectNumerator); w.Write(info.PixelAspectDenominator);
                w.Write(info.FrameRate); w.Write(info.FrameCount);
                w.Write(1); // VideoClip's native MP4 format identifier
                w.Write(info.AudioTracks.Count);
                foreach (var track in info.AudioTracks) w.Write(track.Channels);
                w.Align();
                w.Write(info.AudioTracks.Count);
                foreach (var track in info.AudioTracks) w.Write(track.SampleRate);
                w.Align();
                w.Write(info.AudioTracks.Count);
                foreach (var track in info.AudioTracks) BundleWriter.String(w, track.Language);
                w.Align();
                w.Write(0); // video shaders: native MP4 clips have no serialized shaders on Windows
                BundleWriter.String(w, "archive:/" + internalName + "/" + resourceName);
                w.Write(0UL); w.Write((ulong)encodedVideo.Length);
                w.Write(false); w.Write(true); // split alpha, sRGB
            });
            return BundleWriter.Build(unityVersion, "runtime-video-" + Guid.NewGuid().ToString("N"),
                new[] { Address }, new[] { clip }, 329, TypeTreeSchema.VideoClip().ToTypeTreeType(329),
                internalName, resourceName, encodedVideo);
        }
    }
}
