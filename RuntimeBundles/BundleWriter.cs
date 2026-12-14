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
            List<byte[]> objects = new() { BundleObject(bundleName, addresses) };
            objects.AddRange(contents);
            AssetsFile file = new()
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
                AssetFileInfo info = AssetFileInfo.Create(file, i + 1L, i == 0 ? 142 : classId);
                info.SetNewData(objects[i]);
                file.Metadata.AddAssetInfo(info);
            }
            return Archive(unityVersion, Data(w => file.Write(w)), internalName, resourceName, resource);
        }

        private static byte[] BundleObject(string name, string[] addresses)
        {
            return Data(writer => WriteBundleObject(writer, name, addresses));
        }

        private static void WriteBundleObject(AssetsFileWriter writer, string name, string[] addresses)
        {
            String(writer, name);
            writer.Write(addresses.Length);
            for (int i = 0; i < addresses.Length; i++) Pointer(writer, i + 2);
            writer.Write(addresses.Length);
            for (int i = 0; i < addresses.Length; i++)
            {
                String(writer, addresses[i]);
                writer.Write(i); writer.Write(1); Pointer(writer, i + 2);
            }
            writer.Write(0); writer.Write(0); Pointer(writer, 0); // main asset
            writer.Write(1u); // runtime compatibility
            String(writer, name);
            writer.Write(0); // dependencies
            writer.Write(false); writer.Align();
            writer.Write(1); // explicit data layout
            writer.Write(0); // path flags
            writer.Write(0); // scene hashes
        }

        private static byte[] Archive(string version, byte[] serialized, string internalName, string resourceName, byte[] resource)
        {
            AssetBundleDirectoryInfo entry = AssetBundleDirectoryInfo.Create(internalName ?? "CAB-" + Guid.NewGuid().ToString("N"), true);
            entry.SetNewData(serialized);
            List<AssetBundleDirectoryInfo> entries = new() { entry };
            if (resource != null)
            {
                AssetBundleDirectoryInfo resourceEntry = AssetBundleDirectoryInfo.Create(resourceName, false);
                resourceEntry.SetNewData(resource);
                entries.Add(resourceEntry);
            }
            AssetBundleFile bundle = new()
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
            using MemoryStream stream = new();
            using AssetsFileWriter writer = new(stream);
            write(writer);
            return stream.ToArray();
        }
        private static void Pointer(AssetsFileWriter w, long id) { w.Write(0); w.Write(id); }
        internal static void String(AssetsFileWriter w, string value) { w.WriteCountStringInt32(value); w.Align(); }
    }
}
