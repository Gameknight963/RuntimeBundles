using System.Text;
using System.Text.Json;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using RuntimeBundles;

if (args.Length == 3 && args[0] == "--native-fallback-probes")
{
    FallbackDependencyProbes.FromRuntimeIdentities(args[1], args[2]);
    return;
}

if (args.Length == 3 && args[0] == "--fallback-probes")
{
    FallbackProbeBuilder.Run(args[1], args[2]);
    return;
}

if (args.Length == 3 && args[0] == "--inspect-shader")
{
    ShaderReferenceInspection.Run(args[1], args[2]);
    return;
}

if (args.Length == 3 && args[0] == "--inspect-compute")
{
    ShaderReferenceInspection.Run(args[1], args[2], 72);
    return;
}

if (args.Length == 2 && args[0] == "--inspect-video")
{
    AssetsManager inspector = new();
    BundleFileInstance input = inspector.LoadBundleFile(args[1]);
    Console.WriteLine(string.Join("\n", input.file.BlockAndDirInfo.DirectoryInfos.Select(x => x.Name)));
    AssetsFileInstance instance = inspector.LoadAssetsFileFromBundle(input, 0, false);
    foreach (AssetFileInfo info in instance.file.Metadata.AssetInfos)
    {
        AssetTypeValueField value = inspector.GetBaseField(instance, info);
        Console.WriteLine($"{info.TypeId} {info.PathId}: {value["m_Name"].AsString}");
        if (info.TypeId != 329) continue;
        foreach (string name in new[] { "m_Format", "Width", "Height", "m_ProxyWidth", "m_ProxyHeight" })
            Console.WriteLine($"{name}: {value[name].AsUInt}");
        Console.WriteLine($"frames: {value["m_FrameCount"].AsULong}, fps: {value["m_FrameRate"].AsDouble}");
        Console.WriteLine($"source: {value["m_ExternalResources"]["m_Source"].AsString}");
        Console.WriteLine($"sRGB: {value["m_sRGB"].AsBool}");
        Console.WriteLine($"channels: {string.Join(",", value["m_AudioChannelCount"]["Array"].Children.Select(x => x.AsUShort))}");
        foreach (AssetTypeValueField shader in value["m_VideoShaders"]["Array"].Children)
            Console.WriteLine($"shader: {shader["m_FileID"].AsInt}/{shader["m_PathID"].AsLong}");
    }
    inspector.UnloadAll();
    return;
}

// This validates structure through AssetsTools.NET's reader. It does not claim
// that Unity can instantiate the native objects; the player suite proves that.
Random random = new(73421);
int checks = 0;
string artifactRoot = Path.GetFullPath(args.Length == 0 ? "artifacts/format-checks" : args[0]);
Directory.CreateDirectory(artifactRoot);
foreach (string version in new[] { "2021.3.35f1", "2022.3.62f3", "6000.3.4f1" })
{
    foreach (int count in new[] { 1, 2, 17 })
    {
        TextAssetData[] inputs = Enumerable.Range(0, count).Select(i =>
        {
            byte[] payload = new byte[i == 0 ? 0 : random.Next(1, 65536)];
            random.NextBytes(payload);
            return new TextAssetData($"Assets\\File-{i}.BYTES", $"file-{i}-\u4e16\u754c", payload);
        }).ToArray();
        byte[] bytes = TextBundleBuilder.Build(version, "format-check", inputs);
        string path = Path.Combine(artifactRoot, $"{version}-{count}.bundle");
        File.WriteAllBytes(path, bytes);
        AssetsManager manager = new();
        try
        {
            BundleFileInstance bundle = manager.LoadBundleFile(new MemoryStream(bytes), path, true);
            Require(bundle.file.Header.Signature == "UnityFS", "Archive signature");
            Require(bundle.file.GetCompressionType() == AssetBundleCompressionType.None, "Compression mode");
            Require(bundle.file.BlockAndDirInfo.DirectoryInfos.Count == 1, "Directory count");
            AssetsFileInstance instance = manager.LoadAssetsFileFromBundle(bundle, 0, false);
            AssetsFile file = instance.file;
            Require(file.Header.Version == 22, "SerializedFile version");
            Require(file.Metadata.UnityVersion == version, "Engine version");
            Require(file.Metadata.TargetPlatform == 19, "Target platform");
            Require(file.Metadata.TypeTreeEnabled, "Embedded type trees");
            Require(file.Metadata.AssetInfos.Count == count + 1, "Object count");
            Require(file.GetAssetsOfType(142).Count == 1, "AssetBundle object count");
            Require(file.GetAssetsOfType(49).Count == count, "TextAsset object count");
            for (int i = 0; i < count; i++)
            {
                AssetFileInfo info = file.GetAssetInfo(i + 2);
                Require(manager.GetBaseField(instance, info)["m_Name"].AsString == inputs[i].Name,
                    "TextAsset decoded using embedded schema");
                Require(info.ByteOffset % 8 == 0, "Object data alignment");
                Require(info.ByteOffset + info.ByteSize <= file.Header.FileSize - file.Header.DataOffset, "Object bounds");
                AssetsFileReader reader = file.Reader;
                reader.Position = info.GetAbsoluteByteOffset(file);
                Require(reader.ReadCountStringInt32() == inputs[i].Name, "UTF-8 name");
                reader.Align();
                int size = reader.ReadInt32();
                Require(size == inputs[i].Bytes.Length, "Payload length");
                Require(reader.ReadBytes(size).SequenceEqual(inputs[i].Bytes), "Exact payload");
            }
            // Read the bundle lookup/preload data independently of the writer.
            AssetFileInfo bundleInfo = file.GetAssetInfo(1);
            Require(manager.GetBaseField(instance, bundleInfo)["m_Name"].AsString == "format-check",
                "AssetBundle decoded using embedded schema");
            AssetsFileReader r = file.Reader;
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
byte[] movie = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "red-blue.mp4"));
Mp4VideoInfo movieInfo = Mp4VideoInfo.Read(movie);
Mp4FormatChecks.Run(movie, Require);
Require(movieInfo.Width == 64 && movieInfo.Height == 48, "MP4 dimensions");
Require(movieInfo.FrameCount == 60 && Math.Abs(movieInfo.FrameRate - 30) < 0.001, "MP4 frame timing");
Require(movieInfo.AudioTracks.Count == 1 && movieInfo.AudioTracks[0].Channels == 2 &&
    movieInfo.AudioTracks[0].SampleRate == 48000, "AAC audio configuration");
Mp4VideoInfo silentInfo = Mp4VideoInfo.Read(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "silent.mp4")));
Require(silentInfo.Width == 96 && silentInfo.Height == 64 && silentInfo.FrameCount == 24, "Silent video metadata");
Require(Math.Abs(silentInfo.FrameRate - 24000.0 / 1001) < 0.00001 && silentInfo.AudioTracks.Count == 0,
    "Fractional frame rate and absent audio");
Mp4VideoInfo monoInfo = Mp4VideoInfo.Read(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "mono.mp4")));
Require(monoInfo.AudioTracks.Count == 1 && monoInfo.AudioTracks[0].Channels == 1 && monoInfo.AudioTracks[0].SampleRate == 44100,
    "AAC mono configuration overrides MP4 sample-entry channel count");
foreach (string version in new[] { "2021.3.35f1", "2022.3.62f3", "6000.3.4f1" })
{
    byte[] videoBundle = VideoBundleBuilder.Build(version, "red-blue", movie);
    string path = Path.Combine(artifactRoot, version + "-video.bundle");
    File.WriteAllBytes(path, videoBundle);
    AssetsManager manager = new();
    try
    {
        BundleFileInstance bundle = manager.LoadBundleFile(new MemoryStream(videoBundle), path);
        Require(bundle.file.BlockAndDirInfo.DirectoryInfos.Count == 2, "Video resource entry");
        AssetsFileInstance file = manager.LoadAssetsFileFromBundle(bundle, 0, false);
        AssetTypeValueField clip = manager.GetBaseField(file, file.file.GetAssetsOfType(329).Single());
        Require(clip["m_Name"].AsString == "red-blue", "Serialized clip name");
        Require(clip["Width"].AsUInt == 64 && clip["Height"].AsUInt == 48, "Serialized video dimensions");
        Require(clip["m_FrameCount"].AsULong == 60 && clip["m_FrameRate"].AsDouble == 30, "Serialized frame timing");
        Require(clip["m_AudioChannelCount"]["Array"].Children.Single().AsUShort == 2, "Serialized channel count");
        AssetBundleDirectoryInfo resource = bundle.file.BlockAndDirInfo.DirectoryInfos[1];
        Require(clip["m_ExternalResources"]["m_Source"].AsString.EndsWith("/" + resource.Name), "Resource path");
        Require(clip["m_ExternalResources"]["m_Size"].AsULong == (ulong)movie.Length, "Resource length");
        bundle.file.DataReader.Position = resource.Offset;
        Require(bundle.file.DataReader.ReadBytes((int)resource.DecompressedSize).SequenceEqual(movie), "Encoded video preserved");
    }
    finally { manager.UnloadAll(); }
}
foreach (int length in new[] { 0, 7, 50, movie.Length / 2 })
{
    try { Mp4VideoInfo.Read(movie.Take(length).ToArray()); throw new Exception("Truncated MP4 accepted."); }
    catch (InvalidDataException) { checks++; }
}
ShaderFormatChecks.Run(artifactRoot, Require);
ShaderLabFormatChecks.Run(Require);
ComputeFormatChecks.Run(artifactRoot, Require);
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
