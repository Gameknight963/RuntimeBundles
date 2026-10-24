using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace RuntimeBundles
{
    public sealed class TextAssetData
    {
        public string Address { get; }
        public string Name { get; }
        public byte[] Bytes { get; }

        public TextAssetData(string address, string name, byte[] bytes)
        {
            if (string.IsNullOrWhiteSpace(address)) throw new ArgumentException("An asset address is required.", nameof(address));
            Address = address.Replace('\\', '/').ToLowerInvariant();
            Name = name ?? throw new ArgumentNullException(nameof(name));
            Bytes = bytes == null ? throw new ArgumentNullException(nameof(bytes)) : (byte[])bytes.Clone();
        }
    }

    // First compatibility profile: Windows, SerializedFile v22, native same-version
    // serialization without type trees. This is deliberately narrower than the future API.
    public static class TextBundleBuilder
    {
        public static byte[] Build(string unityVersion, string bundleName, params TextAssetData[] assets)
        {
            if (string.IsNullOrWhiteSpace(unityVersion)) throw new ArgumentException("Unity version is required.", nameof(unityVersion));
            if (string.IsNullOrWhiteSpace(bundleName)) throw new ArgumentException("Bundle name is required.", nameof(bundleName));
            if (assets == null || assets.Length == 0) throw new ArgumentException("At least one asset is required.", nameof(assets));
            if (assets.Any(a => a == null)) throw new ArgumentException("Assets cannot contain null.", nameof(assets));
            if (assets.Select(a => a.Address).Distinct(StringComparer.Ordinal).Count() != assets.Length)
                throw new ArgumentException("Asset addresses must be unique after normalization.", nameof(assets));

            var objects = new List<byte[]> { BundleObject(bundleName, assets) };
            objects.AddRange(assets.Select(a => Data(w => { String(w, a.Name); w.Write(a.Bytes.Length); w.Write(a.Bytes); Align(w, 4); })));
            return Archive(unityVersion, SerializedFile(unityVersion, objects));
        }

        private static byte[] BundleObject(string name, TextAssetData[] assets)
        {
            return Data(w =>
            {
                String(w, name);
                w.Write(assets.Length);
                for (int i = 0; i < assets.Length; i++) Pointer(w, i + 2);
                w.Write(assets.Length);
                for (int i = 0; i < assets.Length; i++)
                {
                    String(w, assets[i].Address);
                    w.Write(i); w.Write(1); Pointer(w, i + 2);
                }
                w.Write(0); w.Write(0); Pointer(w, 0); // main asset
                w.Write(1u); // runtime compatibility
                String(w, name);
                w.Write(0); // dependencies
                w.Write(false); Align(w, 4);
                w.Write(1); // explicit data layout
                w.Write(0); // path flags
                w.Write(0); // scene hashes
            });
        }

        private static byte[] SerializedFile(string version, List<byte[]> objects)
        {
            var offsets = new List<long>();
            byte[] body = Data(w =>
            {
                foreach (byte[] obj in objects) { Align(w, 8); offsets.Add(w.BaseStream.Position); w.Write(obj); }
            });
            // The 48-byte header is divisible by four, so relative metadata alignment
            // is the same as absolute alignment for this format.
            byte[] metadata = Data(w =>
            {
                CString(w, version); w.Write(19); // StandaloneWindows64
                w.Write(false); // type trees disabled; requires matching native layouts
                w.Write(2);
                foreach (int classId in new[] { 142, 49 })
                {
                    w.Write(classId); w.Write(false); w.Write((short)-1); w.Write(new byte[16]);
                }
                w.Write(objects.Count); Align(w, 4);
                for (int i = 0; i < objects.Count; i++)
                {
                    w.Write((long)i + 1); w.Write(offsets[i]); w.Write((uint)objects[i].Length); w.Write(i == 0 ? 0 : 1);
                }
                w.Write(0); // script types
                w.Write(0); // external files
                w.Write(0); // referenced types
                CString(w, "");
            });
            long dataOffset = Math.Max(4096, (48 + metadata.Length + 15) & ~15);
            return Data(w =>
            {
                BE32(w, 0); BE32(w, 0); BE32(w, 22); BE32(w, 0);
                w.Write(new byte[4]); // little-endian metadata and objects
                BE32(w, (uint)metadata.Length); BE64(w, dataOffset + body.Length); BE64(w, dataOffset); BE64(w, 0);
                w.Write(metadata);
                while (w.BaseStream.Position < dataOffset) w.Write((byte)0);
                w.Write(body);
            });
        }

        private static byte[] Archive(string version, byte[] serialized)
        {
            // A unique internal file name avoids collisions between live bundles.
            string internalName = "CAB-" + Guid.NewGuid().ToString("N");
            byte[] blockInfo = Data(w =>
            {
                w.Write(new byte[16]); BE32(w, 1);
                BE32(w, (uint)serialized.Length); BE32(w, (uint)serialized.Length); BE16(w, 0);
                BE32(w, 1); BE64(w, 0); BE64(w, serialized.Length); BE32(w, 4); CString(w, internalName);
            });
            return Data(w =>
            {
                CString(w, "UnityFS"); BE32(w, 7); CString(w, "5.x.x"); CString(w, version);
                long sizePosition = w.BaseStream.Position;
                BE64(w, 0); BE32(w, (uint)blockInfo.Length); BE32(w, (uint)blockInfo.Length); BE32(w, 0x40);
                Align(w, 16); w.Write(blockInfo); w.Write(serialized);
                long end = w.BaseStream.Position;
                w.BaseStream.Position = sizePosition; BE64(w, end); w.BaseStream.Position = end;
            });
        }

        private static byte[] Data(Action<BinaryWriter> write)
        {
            using (var stream = new MemoryStream())
            { using (var writer = new BinaryWriter(stream, Encoding.UTF8, true)) write(writer); return stream.ToArray(); }
        }
        private static void Pointer(BinaryWriter w, long id) { w.Write(0); w.Write(id); }
        private static void String(BinaryWriter w, string value)
        { byte[] bytes = Encoding.UTF8.GetBytes(value); w.Write(bytes.Length); w.Write(bytes); Align(w, 4); }
        private static void CString(BinaryWriter w, string value) { w.Write(Encoding.UTF8.GetBytes(value)); w.Write((byte)0); }
        private static void Align(BinaryWriter w, int size) { while (w.BaseStream.Position % size != 0) w.Write((byte)0); }
        private static void BE16(BinaryWriter w, ushort value) { w.Write((byte)(value >> 8)); w.Write((byte)value); }
        private static void BE32(BinaryWriter w, uint value) { for (int s = 24; s >= 0; s -= 8) w.Write((byte)(value >> s)); }
        private static void BE64(BinaryWriter w, long value) { for (int s = 56; s >= 0; s -= 8) w.Write((byte)(value >> s)); }
    }
}
