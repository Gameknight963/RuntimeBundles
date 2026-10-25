using System;
using System.Collections.Generic;
using System.IO;
using AssetsTools.NET;

namespace RuntimeBundles
{
    internal static class BundleWriter
    {
        internal static byte[] Build(string unityVersion, string bundleName, string[] addresses,
            byte[][] contents, int classId, TypeTreeType assetType,
            string internalName = null, string resourceName = null, byte[] resource = null)
        {
            var objects = new List<byte[]> { BundleObject(bundleName, addresses) };
            objects.AddRange(contents);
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
                        assetType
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
                var info = AssetFileInfo.Create(file, i + 1L, i == 0 ? 142 : classId);
                info.SetNewData(objects[i]);
                file.Metadata.AddAssetInfo(info);
            }
            return Archive(unityVersion, Data(w => file.Write(w)), internalName, resourceName, resource);
        }

        private static byte[] BundleObject(string name, string[] addresses)
        {
            return Data(w =>
            {
                String(w, name);
                w.Write(addresses.Length);
                for (int i = 0; i < addresses.Length; i++) Pointer(w, i + 2);
                w.Write(addresses.Length);
                for (int i = 0; i < addresses.Length; i++)
                {
                    String(w, addresses[i]);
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

        private static byte[] Archive(string version, byte[] serialized, string internalName, string resourceName, byte[] resource)
        {
            var entry = AssetBundleDirectoryInfo.Create(internalName ?? "CAB-" + Guid.NewGuid().ToString("N"), true);
            entry.SetNewData(serialized);
            var entries = new List<AssetBundleDirectoryInfo> { entry };
            if (resource != null)
            {
                var resourceEntry = AssetBundleDirectoryInfo.Create(resourceName, false);
                resourceEntry.SetNewData(resource);
                entries.Add(resourceEntry);
            }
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
                    DirectoryInfos = entries
                }
            };
            // Every entry is new content, so no source bundle or reader is needed.
            return Data(w => bundle.Write(w));
        }

        internal static byte[] Data(Action<AssetsFileWriter> write)
        {
            using (var stream = new MemoryStream())
            { using (var writer = new AssetsFileWriter(stream)) write(writer); return stream.ToArray(); }
        }
        private static void Pointer(AssetsFileWriter w, long id) { w.Write(0); w.Write(id); }
        internal static void String(AssetsFileWriter w, string value) { w.WriteCountStringInt32(value); w.Align(); }
    }
}
