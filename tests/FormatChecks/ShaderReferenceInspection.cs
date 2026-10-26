using System.Text;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using LZ4ps;

internal static class ShaderReferenceInspection
{
    internal static void Run(string path, string output, int classId = 48)
    {
        Directory.CreateDirectory(output);
        AssetsManager manager = new();
        try
        {
            BundleFileInstance bundle = manager.LoadBundleFile(path);
            AssetsFileInstance file = manager.LoadAssetsFileFromBundle(bundle, 0, false);
            AssetFileInfo info = file.file.GetAssetsOfType(classId).Single();
            AssetTypeValueField shader = manager.GetBaseField(file, info);
            using StreamWriter dump = new(Path.Combine(output, "fields.txt"));
            Dump(shader, dump, 0);
            TypeTreeType type = file.file.Metadata.TypeTreeTypes[info.TypeIdOrIndex];
            type.TypeHash = Hash128.NewBlankHash();
            using AssetsFileWriter writer = new(Path.Combine(output, "schema.bin"));
            type.Write(writer, 22, true);
            if (classId == 72)
            {
                foreach (AssetTypeValueField platform in shader["variants"]["Array"].Children)
                    foreach (AssetTypeValueField kernel in platform["kernels"]["Array"].Children)
                    {
                        if (!kernel["variantMap"].IsDummy)
                            foreach (AssetTypeValueField variant in kernel["variantMap"]["Array"].Children)
                                File.WriteAllBytes(Path.Combine(output, platform["targetRenderer"].AsInt + "-" + kernel["name"].AsString + "-" + variant["first"].AsString + ".bin"), variant["second"]["code"]["Array"].AsByteArray);
                        else
                            for (int i = 0; i < kernel["uniqueVariants"]["Array"].Children.Count; i++)
                                File.WriteAllBytes(Path.Combine(output, platform["targetRenderer"].AsInt + "-" + kernel["name"].AsString + "-" + i + ".bin"), kernel["uniqueVariants"]["Array"][i]["code"]["Array"].AsByteArray);
                    }
                return;
            }
            if (classId != 48) return;
            byte[] compressed = shader["compressedBlob"]["Array"].AsByteArray;
            File.WriteAllBytes(Path.Combine(output, "compressed.bin"), compressed);
            List<AssetTypeValueField> offsets = shader["offsets"]["Array"][0]["Array"].Children;
            List<AssetTypeValueField> compressedLengths = shader["compressedLengths"]["Array"][0]["Array"].Children;
            List<AssetTypeValueField> lengths = shader["decompressedLengths"]["Array"][0]["Array"].Children;
            for (int i = 0; i < offsets.Count; i++)
            {
                byte[] data = LZ4Codec.Decode32(compressed, (int)offsets[i].AsUInt, (int)compressedLengths[i].AsUInt, (int)lengths[i].AsUInt);
                File.WriteAllBytes(Path.Combine(output, "segment-" + i + ".bin"), data);
                Console.WriteLine("segment " + i + ": " + data.Length + " bytes");
                if (i != 0) continue;
                using MemoryStream stream = new(data);
                using BinaryReader reader = new(stream);
                int count = reader.ReadInt32();
                for (int entry = 0; entry < count; entry++)
                {
                    int offset = reader.ReadInt32(), size = reader.ReadInt32(), segment = reader.ReadInt32();
                    Console.WriteLine("program " + entry + ": offset=" + offset + ", size=" + size + ", segment=" + segment);
                    if (segment == 0) File.WriteAllBytes(Path.Combine(output, "program-" + entry + ".bin"), data.Skip(offset).Take(size).ToArray());
                }
            }
            Console.WriteLine("Shader reference exported to " + output);
        }
        finally { manager.UnloadAll(); }
    }

    private static void Dump(AssetTypeValueField field, TextWriter writer, int depth)
    {
        string value = field.Value == null ? "" : field.Value.ValueType == AssetValueType.ByteArray
            ? "bytes[" + field.AsByteArray.Length + "]" + (field.AsByteArray.Length < 33 ? " " + Convert.ToHexString(field.AsByteArray) : "") : field.Value.ToString();
        writer.WriteLine(new string(' ', depth * 2) + field.TypeName + " " + field.FieldName + " = " + value);
        foreach (AssetTypeValueField child in field.Children) Dump(child, writer, depth + 1);
    }
}
