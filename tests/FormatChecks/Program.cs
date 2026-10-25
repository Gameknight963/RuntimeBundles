using System.Text;
using System.Text.Json;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using RuntimeBundles;

// This validates structure through AssetsTools.NET's reader. It does not claim
// that Unity can instantiate the native objects; the player suite proves that.
var random = new Random(73421);
int checks = 0;
string artifactRoot = Path.GetFullPath(args.Length == 0 ? "artifacts/format-checks" : args[0]);
Directory.CreateDirectory(artifactRoot);
foreach (string version in new[] { "2021.3.35f1", "2022.3.62f3", "6000.3.4f1" })
{
    foreach (int count in new[] { 1, 2, 17 })
    {
        var inputs = Enumerable.Range(0, count).Select(i =>
        {
            byte[] payload = new byte[i == 0 ? 0 : random.Next(1, 65536)];
            random.NextBytes(payload);
            return new TextAssetData($"Assets\\File-{i}.BYTES", $"file-{i}-\u4e16\u754c", payload);
        }).ToArray();
        byte[] bytes = TextBundleBuilder.Build(version, "format-check", inputs);
        string path = Path.Combine(artifactRoot, $"{version}-{count}.bundle");
        File.WriteAllBytes(path, bytes);
        var manager = new AssetsManager();
        try
        {
            var bundle = manager.LoadBundleFile(new MemoryStream(bytes), path, true);
            Require(bundle.file.Header.Signature == "UnityFS", "Archive signature");
            Require(bundle.file.GetCompressionType() == AssetBundleCompressionType.None, "Compression mode");
            Require(bundle.file.BlockAndDirInfo.DirectoryInfos.Count == 1, "Directory count");
            var instance = manager.LoadAssetsFileFromBundle(bundle, 0, false);
            var file = instance.file;
            Require(file.Header.Version == 22, "SerializedFile version");
            Require(file.Metadata.UnityVersion == version, "Engine version");
            Require(file.Metadata.TargetPlatform == 19, "Target platform");
            Require(file.Metadata.TypeTreeEnabled, "Embedded type trees");
            Require(file.Metadata.AssetInfos.Count == count + 1, "Object count");
            Require(file.GetAssetsOfType(142).Count == 1, "AssetBundle object count");
            Require(file.GetAssetsOfType(49).Count == count, "TextAsset object count");
            for (int i = 0; i < count; i++)
            {
                var info = file.GetAssetInfo(i + 2);
                Require(manager.GetBaseField(instance, info)["m_Name"].AsString == inputs[i].Name,
                    "TextAsset decoded using embedded schema");
                Require(info.ByteOffset % 8 == 0, "Object data alignment");
                Require(info.ByteOffset + info.ByteSize <= file.Header.FileSize - file.Header.DataOffset, "Object bounds");
                var reader = file.Reader;
                reader.Position = info.GetAbsoluteByteOffset(file);
                Require(reader.ReadCountStringInt32() == inputs[i].Name, "UTF-8 name");
                reader.Align();
                int size = reader.ReadInt32();
                Require(size == inputs[i].Bytes.Length, "Payload length");
                Require(reader.ReadBytes(size).SequenceEqual(inputs[i].Bytes), "Exact payload");
            }
            // Read the bundle lookup/preload data independently of the writer.
            var bundleInfo = file.GetAssetInfo(1);
            Require(manager.GetBaseField(instance, bundleInfo)["m_Name"].AsString == "format-check",
                "AssetBundle decoded using embedded schema");
            var r = file.Reader;
            r.Position = bundleInfo.GetAbsoluteByteOffset(file);
            Require(r.ReadCountStringInt32() == "format-check", "Bundle object name"); r.Align();
            Require(r.ReadInt32() == count, "Preload table count");
            for (int i = 0; i < count; i++)
            { Require(r.ReadInt32() == 0 && r.ReadInt64() == i + 2, "Local preload reference"); }
            Require(r.ReadInt32() == count, "Container count");
            for (int i = 0; i < count; i++)
            {
                Require(r.ReadCountStringInt32() == inputs[i].Address, "Normalized address"); r.Align();
                Require(r.ReadInt32() == i && r.ReadInt32() == 1, "Preload slice");
                Require(r.ReadInt32() == 0 && r.ReadInt64() == i + 2, "Asset reference");
            }
            Console.WriteLine($"PASS {version}: {count} objects, {bytes.Length} bytes");
        }
        finally { manager.UnloadAll(); }
    }
}
Reject(() => TextBundleBuilder.Build("2022.3.62f3", "x"), "empty asset list");
Reject(() => new TextAssetData("", "x", Array.Empty<byte>()), "empty address");
Reject(() => TextBundleBuilder.Build("2022.3.62f3", "x",
    new TextAssetData("Assets/X", "x", Array.Empty<byte>()),
    new TextAssetData("assets/x", "y", Array.Empty<byte>())), "duplicate normalized address");
File.WriteAllText(Path.Combine(artifactRoot, "results.json"), JsonSerializer.Serialize(new
{
    passed = true,
    checks,
    parser = "AssetsTools.NET 3.0.5",
    unityPlayerVerified = false,
    completedUtc = DateTime.UtcNow
}, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"PASS: {checks} structural and contract checks. Unity player verification is separate.");

void Require(bool condition, string message)
{
    checks++;
    if (!condition) throw new Exception(message);
}
void Reject(Action action, string message)
{
    try { action(); }
    catch (ArgumentException) { checks++; return; }
    throw new Exception("Expected rejection: " + message);
}
