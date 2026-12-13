using AssetsTools.NET;
using AssetsTools.NET.Extra;
using RuntimeBundles;
using System.Text.Json;

internal static class FallbackDependencyProbes
{
    private const string Source = @"
float4 Vert(float4 p:POSITION):SV_POSITION { return float4(p.xy * 2 - 1, 0, 1); }
float4 Frag():SV_Target { return float4(0.2, 0.7, 0.4, 1); }
";

    internal static void FromRuntimeIdentities(string inputPath, string directory)
    {
        using JsonDocument input = JsonDocument.Parse(File.ReadAllText(inputPath));
        string version = input.RootElement.GetProperty("unityVersion").GetString()!;
        Directory.CreateDirectory(directory);
        List<object> evidence = new();
        foreach (JsonElement identity in input.RootElement.GetProperty("identities").EnumerateArray())
        {
            string label = "native-" + identity.GetProperty("label").GetString();
            byte[] bytes = ShaderBundleBuilder.Build(version, "RuntimeBundles/DependencyProbe-" + label, new ShaderDefinition
            { Lod = 600, Passes = new[] { new ShaderPass { Source = Source } } });
            AssetsManager manager = new();
            try
            {
                using MemoryStream stream = new(bytes);
                BundleFileInstance bundle = manager.LoadBundleFile(stream, "generated.bundle");
                AssetsFileInstance file = manager.LoadAssetsFileFromBundle(bundle, 0, false);
                AssetFileInfo info = file.file.GetAssetsOfType(48).Single();
                AssetTypeValueField shader = manager.GetBaseField(file, info);
                shader["m_ParsedForm"]["m_FallbackName"].AsString = identity.GetProperty("shaderName").GetString();
                file.file.Metadata.Externals.Add(new AssetsFileExternal
                {
                    VirtualAssetPathName = "", PathName = identity.GetProperty("filePath").GetString(), Type = 0
                });
                AssetTypeValueField pointer = ValueBuilder.DefaultValueFieldFromArrayTemplate(shader["m_Dependencies"]["Array"]);
                pointer["m_FileID"].AsInt = 1;
                pointer["m_PathID"].AsLong = identity.GetProperty("pathId").GetInt64();
                shader["m_Dependencies"]["Array"].Children.Add(pointer);
                info.SetNewData(shader.WriteToByteArray());
                Evidence(label, file, shader, evidence);
                Save(bundle, file, directory, label, false);
            }
            finally { manager.UnloadAll(); }
        }
        File.WriteAllText(Path.Combine(directory, "native-dependency-experiments.json"), JsonSerializer.Serialize(evidence, new JsonSerializerOptions { WriteIndented = true }));
        File.WriteAllText(Path.Combine(directory, "native-identities-used.json"), input.RootElement.GetRawText());
    }

    internal static void Run(string version, string directory)
    {
        AssetsManager manager = new();
        try
        {
            BundleFileInstance customBundle = manager.LoadBundleFile(Path.Combine(directory, "..", "shader-reference", "fallback-reference.bundle"));
            AssetsFileInstance custom = manager.LoadAssetsFileFromBundle(customBundle, 0, false);
            AssetTypeValueField customShader = manager.GetBaseField(custom, custom.file.GetAssetsOfType(48).Single());
            BundleFileInstance standardBundle = manager.LoadBundleFile(Path.Combine(directory, "..", "shader-reference", "fallback-standard.bundle"));
            AssetsFileInstance standard = manager.LoadAssetsFileFromBundle(standardBundle, 0, false);
            AssetTypeValueField standardShader = standard.file.GetAssetsOfType(48).Select(info => manager.GetBaseField(standard, info))
                .Single(shader => shader["m_ParsedForm"]["m_Name"].AsString == "RuntimeBundles/FallbackStandardReference");
            List<object> evidence = new();
            Generate(version, directory, "custom-linked", "RuntimeBundles/FallbackTarget", custom, customShader, false, false, custom.file.Metadata.Externals[0], evidence);
            Generate(version, directory, "custom-deps-only", "", custom, customShader, false, false, custom.file.Metadata.Externals[0], evidence);
            Generate(version, directory, "custom-wrong-name", "RuntimeBundles/NotTheFallback", custom, customShader, false, false, custom.file.Metadata.Externals[0], evidence);
            Generate(version, directory, "custom-external-only", "RuntimeBundles/FallbackTarget", custom, customShader, false, true, custom.file.Metadata.Externals[0], evidence);
            Generate(version, directory, "standard-direct", "Standard", standard, standardShader, true, false, custom.file.Metadata.Externals[0], evidence);
            Generate(version, directory, "standard-closure", "Standard", standard, standardShader, false, false, custom.file.Metadata.Externals[0], evidence);
            Ablate(directory, "editor-no-shader-deps", true, false, false, evidence);
            Ablate(directory, "editor-no-name", false, true, false, evidence);
            Ablate(directory, "editor-no-bundle-deps", false, false, true, evidence);
            Local(version, directory, false, evidence);
            Local(version, directory, true, evidence);
            File.WriteAllText(Path.Combine(directory, "dependency-experiments.json"), JsonSerializer.Serialize(evidence, new JsonSerializerOptions { WriteIndented = true }));
        }
        finally { manager.UnloadAll(); }
    }

    private static void Local(string version, string directory, bool preload, List<object> evidence)
    {
        string label = preload ? "local-preloaded" : "local-minimal";
        string name = "RuntimeBundles/LocalTarget-" + label;
        byte[] bytes = ShaderBundleBuilder.Build(version, "RuntimeBundles/DependencyProbe-" + label, new ShaderDefinition
        { Lod = 600, Passes = new[] { new ShaderPass { Source = Source } } });
        AssetsManager manager = new();
        try
        {
            using MemoryStream input = new(bytes);
            BundleFileInstance bundle = manager.LoadBundleFile(input, "probe.bundle");
            AssetsFileInstance file = manager.LoadAssetsFileFromBundle(bundle, 0, false);
            BundleFileInstance targetBundle = manager.LoadBundleFile(Path.Combine(directory, "..", "shader-reference", "fallback-target.bundle"));
            AssetsFileInstance targetFile = manager.LoadAssetsFileFromBundle(targetBundle, 0, false);
            AssetTypeValueField target = manager.GetBaseField(targetFile, targetFile.file.GetAssetsOfType(48).Single());
            target["m_Name"].AsString = name;
            target["m_ParsedForm"]["m_Name"].AsString = name;
            AssetFileInfo targetInfo = AssetFileInfo.Create(file.file, 3, 48);
            targetInfo.SetNewData(target.WriteToByteArray());
            file.file.Metadata.AddAssetInfo(targetInfo);
            AssetFileInfo primaryInfo = file.file.GetAssetInfo(2);
            AssetTypeValueField primary = manager.GetBaseField(file, primaryInfo);
            primary["m_ParsedForm"]["m_FallbackName"].AsString = name;
            AssetTypeValueField pointer = ValueBuilder.DefaultValueFieldFromArrayTemplate(primary["m_Dependencies"]["Array"]);
            pointer["m_FileID"].AsInt = 0; pointer["m_PathID"].AsLong = 3;
            primary["m_Dependencies"]["Array"].Children.Add(pointer);
            primaryInfo.SetNewData(primary.WriteToByteArray());
            if (preload)
            {
                AssetFileInfo bundleInfo = file.file.GetAssetsOfType(142).Single();
                AssetTypeValueField root = manager.GetBaseField(file, bundleInfo);
                AssetTypeValueField array = root["m_PreloadTable"]["Array"];
                AssetTypeValueField entry = ValueBuilder.DefaultValueFieldFromArrayTemplate(array);
                entry["m_FileID"].AsInt = 0; entry["m_PathID"].AsLong = 3;
                array.Children.Add(entry);
                foreach (AssetTypeValueField pair in root["m_Container"]["Array"].Children)
                    pair["second"]["preloadSize"].AsInt = array.Children.Count;
                bundleInfo.SetNewData(root.WriteToByteArray());
            }
            Evidence(label, file, primary, evidence);
            Save(bundle, file, directory, label, false);
        }
        finally { manager.UnloadAll(); }
    }

    private static void Generate(string version, string directory, string label, string fallback, AssetsFileInstance source,
        AssetTypeValueField sourceShader, bool directOnly, bool externalOnly, AssetsFileExternal prototype, List<object> evidence)
    {
        byte[] bytes = ShaderBundleBuilder.Build(version, "RuntimeBundles/DependencyProbe-" + label, new ShaderDefinition
        { Lod = 600, Passes = new[] { new ShaderPass { Source = Source } } });
        AssetsManager manager = new();
        try
        {
            using MemoryStream input = new(bytes);
            BundleFileInstance bundle = manager.LoadBundleFile(input, "probe.bundle");
            AssetsFileInstance file = manager.LoadAssetsFileFromBundle(bundle, 0, false);
            AssetFileInfo info = file.file.GetAssetsOfType(48).Single();
            AssetTypeValueField shader = manager.GetBaseField(file, info);
            shader["m_ParsedForm"]["m_FallbackName"].AsString = fallback;
            List<AssetTypeValueField> pointers = shader["m_Dependencies"]["Array"].Children;
            bool standard = label.StartsWith("standard", StringComparison.Ordinal);
            if (standard)
            {
                string assetFile = source.parentBundle.file.BlockAndDirInfo.DirectoryInfos[0].Name;
                file.file.Metadata.Externals.Add(new AssetsFileExternal
                {
                    VirtualAssetPathName = prototype.VirtualAssetPathName, Guid = prototype.Guid, Type = prototype.Type,
                    PathName = "archive:/" + assetFile + "/" + assetFile
                });
            }
            if (!directOnly) file.file.Metadata.Externals.AddRange(source.file.Metadata.Externals);
            foreach (AssetTypeValueField pointer in sourceShader["m_Dependencies"]["Array"].Children)
            {
                if (externalOnly) continue;
                int fileId = pointer["m_FileID"].AsInt;
                if (directOnly && fileId != 0) continue;
                AssetTypeValueField copy = ValueBuilder.DefaultValueFieldFromArrayTemplate(shader["m_Dependencies"]["Array"]);
                copy["m_FileID"].AsInt = standard ? fileId + 1 : fileId;
                copy["m_PathID"].AsLong = pointer["m_PathID"].AsLong;
                pointers.Add(copy);
            }
            info.SetNewData(shader.WriteToByteArray());
            Evidence(label, file, shader, evidence);
            Save(bundle, file, directory, label, false);
        }
        finally { manager.UnloadAll(); }
    }

    private static void Ablate(string directory, string label, bool removeShaderDependencies, bool removeName, bool removeBundleDependencies, List<object> evidence)
    {
        AssetsManager manager = new();
        try
        {
            BundleFileInstance bundle = manager.LoadBundleFile(Path.Combine(directory, "..", "shader-reference", "fallback-reference.bundle"));
            AssetsFileInstance file = manager.LoadAssetsFileFromBundle(bundle, 0, false);
            AssetFileInfo shaderInfo = file.file.GetAssetsOfType(48).Single();
            AssetTypeValueField shader = manager.GetBaseField(file, shaderInfo);
            shader["m_Name"].AsString = "RuntimeBundles/DependencyProbe-" + label;
            shader["m_ParsedForm"]["m_Name"].AsString = "RuntimeBundles/DependencyProbe-" + label;
            if (removeShaderDependencies) shader["m_Dependencies"]["Array"].Children.Clear();
            if (removeName) shader["m_ParsedForm"]["m_FallbackName"].AsString = "";
            shaderInfo.SetNewData(shader.WriteToByteArray());
            AssetFileInfo bundleInfo = file.file.GetAssetsOfType(142).Single();
            AssetTypeValueField root = manager.GetBaseField(file, bundleInfo);
            root["m_Name"].AsString = label;
            root["m_AssetBundleName"].AsString = label;
            if (removeBundleDependencies)
            {
                root["m_Dependencies"]["Array"].Children.Clear();
                AssetTypeValueField preload = root["m_PreloadTable"]["Array"];
                preload.Children.RemoveAll(pointer => pointer["m_FileID"].AsInt != 0 || pointer["m_PathID"].AsLong != shaderInfo.PathId);
                foreach (AssetTypeValueField pair in root["m_Container"]["Array"].Children)
                {
                    pair["second"]["preloadIndex"].AsInt = 0;
                    pair["second"]["preloadSize"].AsInt = preload.Children.Count;
                }
            }
            bundleInfo.SetNewData(root.WriteToByteArray());
            Evidence(label, file, shader, evidence);
            Save(bundle, file, directory, label, true);
        }
        finally { manager.UnloadAll(); }
    }

    private static void Evidence(string label, AssetsFileInstance file, AssetTypeValueField shader, List<object> evidence)
    {
        evidence.Add(new
        {
            label,
            fallbackName = shader["m_ParsedForm"]["m_FallbackName"].AsString,
            externals = file.file.Metadata.Externals.Select(external => new
            { path = external.PathName, type = external.Type, guid = external.Guid.ToString() }).ToArray(),
            shaderDependencies = shader["m_Dependencies"]["Array"].Children.Select(pointer => new
            { fileId = pointer["m_FileID"].AsInt, pathId = pointer["m_PathID"].AsLong }).ToArray()
        });
    }

    private static void Save(BundleFileInstance bundle, AssetsFileInstance file, string directory, string label, bool rename)
    {
        using MemoryStream data = new();
        using AssetsFileWriter writer = new(data);
        file.file.Write(writer);
        AssetBundleDirectoryInfo entry = bundle.file.BlockAndDirInfo.DirectoryInfos[0];
        if (rename) entry.Name = "CAB-" + Guid.NewGuid().ToString("N");
        entry.SetNewData(data.ToArray());
        using AssetsFileWriter output = new(Path.Combine(directory, "fallback-dependency-" + label + ".bundle"));
        bundle.file.Write(output);
    }
}
