using System;
using System.IO;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace RuntimeBundles
{
    internal static class SerializedAssets
    {
        internal static TypeTreeType LoadSchema(string version, string assetType)
        {
            if (string.IsNullOrWhiteSpace(version)) throw new ArgumentException("Unity version is required.", nameof(version));
            string[] parts = version.Split('.');
            string profile = parts.Length >= 2 ? parts[0] + "." + parts[1] : "";
            if (profile != "2021.3" && profile != "2022.3" && profile != "6000.3")
                throw new NotSupportedException("No " + assetType + " serialization profile for Unity " + version + ".");
            // These resources contain type definitions only, with no Shader objects or compiled code.
            using Stream stream = typeof(SerializedAssets).Assembly.GetManifestResourceStream("RuntimeBundles.Schemas." + assetType + "-" + profile + ".bin")
                ?? throw new InvalidOperationException("Missing embedded " + assetType + " schema.");
            using AssetsFileReader reader = new(stream);
            TypeTreeType type = new();
            type.Read(reader, 22, true, false);
            return type;
        }

        internal static AssetTypeValueField Append(AssetTypeValueField vector)
        {
            AssetTypeValueField array = vector["Array"];
            AssetTypeValueField element = ValueBuilder.DefaultValueFieldFromArrayTemplate(array);
            array.Children.Add(element);
            return element;
        }

    }
}
