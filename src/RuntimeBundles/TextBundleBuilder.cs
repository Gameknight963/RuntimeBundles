using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;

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

    // First compatibility profile: Windows, SerializedFile v22 with release type trees.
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
            objects.AddRange(assets.Select(a => Data(w => { String(w, a.Name); w.Write(a.Bytes.Length); w.Write(a.Bytes); w.Align(); })));
            var file = new AssetsFile
            {
                Header = new AssetsFileHeader { Version = 22 },
                Metadata = new AssetsFileMetadata
                {
                    UnityVersion = unityVersion,
                    TargetPlatform = 19, // StandaloneWindows64
                    TypeTreeEnabled = true,
                    TypeTreeTypes = new List<TypeTreeType>
                    {
                        TypeTreeSchema.AssetBundle().ToTypeTreeType(142),
                        TypeTreeSchema.TextAsset().ToTypeTreeType(49)
                    },
                    AssetInfos = new List<AssetFileInfo>(),
                    ScriptTypes = new List<AssetPPtr>(),
                    Externals = new List<AssetsFileExternal>(),
                    RefTypes = new List<TypeTreeType>(),
                    UserInformation = ""
                }
            };
            for (int i = 0; i < objects.Count; i++)
            {
                var info = AssetFileInfo.Create(file, i + 1L, i == 0 ? 142 : 49);
                info.SetNewData(objects[i]);
                file.Metadata.AddAssetInfo(info);
            }
            return Archive(unityVersion, Data(w => file.Write(w)));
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
                w.Write(false); w.Align();
                w.Write(1); // explicit data layout
                w.Write(0); // path flags
                w.Write(0); // scene hashes
            });
        }

        private static byte[] Archive(string version, byte[] serialized)
        {
            var entry = AssetBundleDirectoryInfo.Create("CAB-" + Guid.NewGuid().ToString("N"), true);
            entry.SetNewData(serialized);
            var bundle = new AssetBundleFile
            {
                Header = new AssetBundleHeader
                {
                    Signature = "UnityFS",
                    Version = 7,
                    GenerationVersion = "5.x.x",
                    EngineVersion = version,
                    FileStreamHeader = new AssetBundleFSHeader { Flags = AssetBundleFSHeaderFlags.HasDirectoryInfo }
                },
                BlockAndDirInfo = new AssetBundleBlockAndDirInfo
                {
                    Hash = Hash128.NewBlankHash(),
                    BlockInfos = Array.Empty<AssetBundleBlockInfo>(),
                    DirectoryInfos = new List<AssetBundleDirectoryInfo> { entry }
                }
            };
            // Every entry is new content, so no source bundle or reader is needed.
            return Data(w => bundle.Write(w));
        }

        private static byte[] Data(Action<AssetsFileWriter> write)
        {
            using (var stream = new MemoryStream())
            { using (var writer = new AssetsFileWriter(stream)) write(writer); return stream.ToArray(); }
        }
        private static void Pointer(AssetsFileWriter w, long id) { w.Write(0); w.Write(id); }
        private static void String(AssetsFileWriter w, string value) { w.WriteCountStringInt32(value); w.Align(); }
    }
}
