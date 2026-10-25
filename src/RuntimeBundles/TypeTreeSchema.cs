using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using AssetsTools.NET;

namespace RuntimeBundles
{
    // Release serialization layouts for the initial AssetBundle/TextAsset profile.
    // Keeping these trees in the file lets Unity convert fields rather than
    // requiring our type hashes to equal its native serialization hashes.
    internal sealed class TypeTreeSchema
    {
        private readonly string type;
        private readonly string name;
        private readonly int size;
        private readonly uint flags;
        private readonly ushort version;
        private readonly TypeTreeSchema[] children;

        private TypeTreeSchema(string type, string name, int size, uint flags = 0,
            ushort version = 1, params TypeTreeSchema[] children)
        { this.type = type; this.name = name; this.size = size; this.flags = flags; this.version = version; this.children = children; }

        public static TypeTreeSchema TextAsset()
        {
            return new TypeTreeSchema("TextAsset", "Base", -1, 0x8000, 1,
                String("m_Name", 0x88001, 0x84001, 0x80001),
                String("m_Script", 0x4008001, 0x4004001, 0x4000001));
        }

        public static TypeTreeSchema AssetBundle()
        {
            return new TypeTreeSchema("AssetBundle", "Base", -1, 0x8000, 3,
                String("m_Name", 0x88001, 0x84001, 0x80001),
                Collection("vector", "m_PreloadTable", 0x4000, Pointer("data")),
                Collection("map", "m_Container", 0x8000,
                    new TypeTreeSchema("pair", "data", -1, 0x8000, 1, String("first"), AssetInfo("second"))),
                AssetInfo("m_MainAsset"),
                new TypeTreeSchema("unsigned int", "m_RuntimeCompatibility", 4),
                String("m_AssetBundleName"),
                Collection("vector", "m_Dependencies", 0xc000, String("data")),
                new TypeTreeSchema("bool", "m_IsStreamedSceneAssetBundle", 1, 0x4000),
                new TypeTreeSchema("int", "m_ExplicitDataLayout", 4),
                new TypeTreeSchema("int", "m_PathFlags", 4),
                Collection("map", "m_SceneHashes", 0x8000,
                    new TypeTreeSchema("pair", "data", -1, 0x8000, 1, String("first"), String("second"))));
        }

        public static TypeTreeSchema VideoClip()
        {
            return new TypeTreeSchema("VideoClip", "Base", -1, 0x8000, 1,
                String("m_Name", 0x88001, 0x84001, 0x80001), String("m_OriginalPath", 0xc001),
                new TypeTreeSchema("unsigned int", "m_ProxyWidth", 4, 1),
                new TypeTreeSchema("unsigned int", "m_ProxyHeight", 4, 1),
                new TypeTreeSchema("unsigned int", "Width", 4, 1),
                new TypeTreeSchema("unsigned int", "Height", 4, 1),
                new TypeTreeSchema("unsigned int", "m_PixelAspecRatioNum", 4, 1),
                new TypeTreeSchema("unsigned int", "m_PixelAspecRatioDen", 4, 1),
                new TypeTreeSchema("double", "m_FrameRate", 8, 1),
                new TypeTreeSchema("UInt64", "m_FrameCount", 8, 1),
                new TypeTreeSchema("int", "m_Format", 4, 1),
                VideoVector("m_AudioChannelCount", 0x4001, new TypeTreeSchema("UInt16", "data", 2, 1)),
                VideoVector("m_AudioSampleRate", 0x4001, new TypeTreeSchema("unsigned int", "data", 4, 1)),
                VideoVector("m_AudioLanguage", 0xc001, String("data", 0x8001)),
                new TypeTreeSchema("vector", "m_VideoShaders", -1, 0xc000, 1,
                    new TypeTreeSchema("Array", "Array", -1, 0x4000, 1,
                        new TypeTreeSchema("int", "size", 4), Pointer("data", "PPtr<Shader>"))),
                new TypeTreeSchema("StreamedResource", "m_ExternalResources", -1, 0x8000, 1,
                    String("m_Source", 0x8001), new TypeTreeSchema("FileSize", "m_Offset", 8, 1),
                    new TypeTreeSchema("UInt64", "m_Size", 8, 1)),
                new TypeTreeSchema("bool", "m_HasSplitAlpha", 1), new TypeTreeSchema("bool", "m_sRGB", 1, 1));
        }

        private static TypeTreeSchema VideoVector(string name, uint arrayFlags, TypeTreeSchema element)
        {
            return new TypeTreeSchema("vector", name, -1, 0xc001, 1,
                new TypeTreeSchema("Array", "Array", -1, arrayFlags, 1,
                    new TypeTreeSchema("int", "size", 4, 1), element));
        }

        private static TypeTreeSchema String(string name, uint flags = 0x8000, uint arrayFlags = 0x4001, uint elementFlags = 1)
        {
            return new TypeTreeSchema("string", name, -1, flags, 1,
                new TypeTreeSchema("Array", "Array", -1, arrayFlags, 1,
                    new TypeTreeSchema("int", "size", 4, elementFlags),
                    new TypeTreeSchema("char", "data", 1, elementFlags)));
        }

        private static TypeTreeSchema Pointer(string name, string pointerType = "PPtr<Object>")
        {
            return new TypeTreeSchema(pointerType, name, 12, 0, 1,
                new TypeTreeSchema("int", "m_FileID", 4, 0x800001),
                new TypeTreeSchema("SInt64", "m_PathID", 8, 0x800001));
        }

        private static TypeTreeSchema AssetInfo(string name)
        {
            return new TypeTreeSchema("AssetInfo", name, 20, 0, 1,
                new TypeTreeSchema("int", "preloadIndex", 4),
                new TypeTreeSchema("int", "preloadSize", 4), Pointer("asset"));
        }

        private static TypeTreeSchema Collection(string type, string name, uint arrayFlags, TypeTreeSchema element)
        {
            return new TypeTreeSchema(type, name, -1, 0x8000, 1,
                new TypeTreeSchema("Array", "Array", -1, arrayFlags, 1,
                    new TypeTreeSchema("int", "size", 4), element));
        }

        public TypeTreeType ToTypeTreeType(int classId)
        {
            var nodes = new List<KeyValuePair<TypeTreeSchema, byte>>();
            Flatten(nodes, 0);
            var offsets = new Dictionary<string, uint>(StringComparer.Ordinal);
            using (var strings = new MemoryStream())
            {
                foreach (var node in nodes)
                {
                    foreach (string text in new[] { node.Key.type, node.Key.name })
                    {
                        if (offsets.ContainsKey(text)) continue;
                        offsets.Add(text, (uint)strings.Position);
                        byte[] encoded = Encoding.UTF8.GetBytes(text);
                        strings.Write(encoded, 0, encoded.Length); strings.WriteByte(0);
                    }
                }
                var typeNodes = new List<TypeTreeNode>();
                for (int i = 0; i < nodes.Count; i++)
                {
                    var node = nodes[i].Key;
                    typeNodes.Add(new TypeTreeNode
                    {
                        Version = node.version,
                        Level = nodes[i].Value,
                        TypeFlags = node.type == "Array" ? TypeTreeNodeFlags.Array : 0,
                        TypeStrOffset = offsets[node.type],
                        NameStrOffset = offsets[node.name],
                        ByteSize = node.size,
                        Index = (uint)i,
                        MetaFlags = node.flags
                    });
                }
                return new TypeTreeType
                {
                    TypeId = classId,
                    ScriptTypeIndex = ushort.MaxValue,
                    TypeHash = Hash128.NewBlankHash(),
                    TypeBlobIsDefinition = true,
                    TypeBlob = new TypeTreeBlob { Nodes = typeNodes, StringBufferBytes = strings.ToArray() },
                    TypeDependencies = Array.Empty<int>()
                };
            }
        }

        private void Flatten(List<KeyValuePair<TypeTreeSchema, byte>> output, byte level)
        {
            output.Add(new KeyValuePair<TypeTreeSchema, byte>(this, level));
            foreach (var child in children) child.Flatten(output, (byte)(level + 1));
        }
    }
}
