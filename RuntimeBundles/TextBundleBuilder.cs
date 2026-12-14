using System;
using System.Linq;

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

            byte[][] contents = assets.Select(a => BundleWriter.Data(w =>
            {
                BundleWriter.String(w, a.Name); w.Write(a.Bytes.Length); w.Write(a.Bytes); w.Align();
            })).ToArray();
            return BundleWriter.Build(unityVersion, bundleName, assets.Select(a => a.Address).ToArray(),
                contents, 49, TypeTreeSchema.TextAsset().ToTypeTreeType(49));
        }
    }

}
