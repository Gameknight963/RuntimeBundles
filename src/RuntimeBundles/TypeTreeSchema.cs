using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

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

        private static TypeTreeSchema String(string name, uint flags = 0x8000, uint arrayFlags = 0x4001, uint elementFlags = 1)
        {
            return new TypeTreeSchema("string", name, -1, flags, 1,
                new TypeTreeSchema("Array", "Array", -1, arrayFlags, 1,
                    new TypeTreeSchema("int", "size", 4, elementFlags),
                    new TypeTreeSchema("char", "data", 1, elementFlags)));
        }

        private static TypeTreeSchema Pointer(string name)
        {
            return new TypeTreeSchema("PPtr<Object>", name, 12, 0, 1,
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

        public void Write(BinaryWriter writer)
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
                writer.Write(nodes.Count); writer.Write((int)strings.Length);
                for (int i = 0; i < nodes.Count; i++)
                {
                    var node = nodes[i].Key;
                    writer.Write(node.version); writer.Write(nodes[i].Value);
                    writer.Write((byte)(node.type == "Array" ? 1 : 0));
                    writer.Write(offsets[node.type]); writer.Write(offsets[node.name]);
                    writer.Write(node.size); writer.Write(i); writer.Write(node.flags);
                    writer.Write(0UL); // reference-type hash, unused for these native types
                }
                writer.Write(strings.ToArray());
                writer.Write(0); // type dependencies (SerializedFile v21+)
            }
        }

        private void Flatten(List<KeyValuePair<TypeTreeSchema, byte>> output, byte level)
        {
            output.Add(new KeyValuePair<TypeTreeSchema, byte>(this, level));
            foreach (var child in children) child.Flatten(output, (byte)(level + 1));
        }
    }
}
