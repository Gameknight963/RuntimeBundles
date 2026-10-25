using System;
using AssetsTools.NET;

namespace RuntimeBundles
{
    public static class VideoBundleBuilder
    {
        internal const string Address = "assets/runtime-video.mp4";

        public static byte[] Build(string unityVersion, string name, byte[] encodedVideo)
        {
            if (string.IsNullOrWhiteSpace(unityVersion)) throw new ArgumentException("Unity version is required.", nameof(unityVersion));
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("A clip name is required.", nameof(name));
            Mp4VideoInfo info = Mp4VideoInfo.Read(encodedVideo);
            string internalName = "CAB-" + Guid.NewGuid().ToString("N");
            string resourceName = internalName + ".resource";
            string resourcePath = "archive:/" + internalName + "/" + resourceName;
            byte[] clip = BundleWriter.Data(writer => WriteClip(writer, name, info, resourcePath, encodedVideo.Length));
            return BundleWriter.Build(unityVersion, "runtime-video-" + Guid.NewGuid().ToString("N"),
                new[] { Address }, new[] { clip }, 329, TypeTreeSchema.VideoClip().ToTypeTreeType(329),
                internalName, resourceName, encodedVideo);
        }

        private static void WriteClip(AssetsFileWriter writer, string name, Mp4VideoInfo info, string resourcePath, int resourceSize)
        {
            BundleWriter.String(writer, name);
            BundleWriter.String(writer, name + ".mp4");
            writer.Write(info.Width); writer.Write(info.Height); writer.Write(info.Width); writer.Write(info.Height);
            writer.Write(info.PixelAspectNumerator); writer.Write(info.PixelAspectDenominator);
            writer.Write(info.FrameRate); writer.Write(info.FrameCount);
            writer.Write(1); // VideoClip's native MP4 format identifier
            writer.Write(info.AudioTracks.Count);
            foreach (VideoAudioTrack track in info.AudioTracks) writer.Write(track.Channels);
            writer.Align();
            writer.Write(info.AudioTracks.Count);
            foreach (VideoAudioTrack track in info.AudioTracks) writer.Write(track.SampleRate);
            writer.Align();
            writer.Write(info.AudioTracks.Count);
            foreach (VideoAudioTrack track in info.AudioTracks) BundleWriter.String(writer, track.Language);
            writer.Align();
            writer.Write(0); // video shaders: native MP4 clips have no serialized shaders on Windows
            BundleWriter.String(writer, resourcePath);
            writer.Write(0UL); writer.Write((ulong)resourceSize);
            writer.Write(false); writer.Write(true); // split alpha, sRGB
        }
    }
}
