using AssetsTools.NET;
using AssetsTools.NET.Extra;
using RuntimeBundles;
using System.Text.Json;

internal static class FallbackProbeBuilder
{
    private const string Source = @"
float4 Vert(float4 p:POSITION):SV_POSITION { return float4(p.xy * 2 - 1, 0, 1); }
float4 Frag():SV_Target { return float4(0.2, 0.7, 0.4, 1); }
";

    internal static void Run(string version, string directory)
    {
        Directory.CreateDirectory(directory);
        Build(version, directory, "none", "");
        Build(version, directory, "custom", "RuntimeBundles/FallbackTarget");
        Build(version, directory, "standard", "Standard");
        BuildRuntimeFallback(version, directory, "custom", "RuntimeBundles/FallbackTarget");
        BuildRuntimeFallback(version, directory, "standard", "Standard");
        BuildRuntimeFallback(version, directory, "missing", "RuntimeBundles/MissingFallback");
        BuildRuntimeFallback(version, directory, "off", null);
        foreach (string name in new[] { "fallback-target", "fallback-reference", "fallback-standard" })
            Inspect(Path.Combine(directory, "..", "shader-reference", name + ".bundle"), Path.Combine(directory, name + ".metadata.json"));
        FallbackDependencyProbes.Run(version, directory);
    }

    private static void BuildRuntimeFallback(string version, string directory, string label, string? fallback)
    {
        string directive = fallback == null ? "Fallback Off" : "Fallback \"" + fallback + "\"";
        string source = "Shader \"RuntimeBundles/RuntimeFallback-" + label + "\" { SubShader { LOD 600 Cull Off ZWrite Off ZTest Always Pass { HLSLPROGRAM\n" +
            "#pragma vertex Vert\n#pragma fragment Frag\n#pragma target 4.0\n" + Source + "\nENDHLSL } } " + directive + " }";
        byte[] bytes = ShaderBundleBuilder.BuildShaderLab(version, source);
        AssetsManager manager = new();
        try
        {
            using MemoryStream input = new(bytes);
            BundleFileInstance bundle = manager.LoadBundleFile(input, "runtime-fallback.bundle");
            AssetsFileInstance file = manager.LoadAssetsFileFromBundle(bundle, 0, false);
            AssetTypeValueField shader = manager.GetBaseField(file, file.file.GetAssetsOfType(48).Single());
            if (file.file.Metadata.Externals.Count != 0 || shader["m_Dependencies"]["Array"].Children.Count != 0)
                throw new Exception("Runtime fallback must not require serialized references.");
            if (shader["m_ShaderIsBaked"].AsBool != (fallback == null) || shader["m_ParsedForm"]["m_FallbackName"].AsString != (fallback ?? ""))
                throw new Exception("Runtime fallback flags or name were not serialized correctly.");
        }
        finally { manager.UnloadAll(); }
        File.WriteAllBytes(Path.Combine(directory, "fallback-runtime-" + label + ".bundle"), bytes);
    }

    private static void Inspect(string path, string output)
    {
        AssetsManager manager = new();
        try
        {
            BundleFileInstance bundle = manager.LoadBundleFile(path);
            AssetsFileInstance file = manager.LoadAssetsFileFromBundle(bundle, 0, false);
            List<object> shaders = new();
            foreach (AssetFileInfo info in file.file.GetAssetsOfType(48))
            {
                AssetTypeValueField shader = manager.GetBaseField(file, info);
                AssetTypeValueField parsed = shader["m_ParsedForm"];
                shaders.Add(new
                {
                    pathId = info.PathId,
                    name = parsed["m_Name"].AsString,
                    fallbackName = parsed["m_FallbackName"].AsString,
                    subshaderLods = parsed["m_SubShaders"]["Array"].Children.Select(sub => sub["m_LOD"].AsInt).ToArray(),
                    dependencies = shader["m_Dependencies"]["Array"].Children.Select(pointer => new
                    { fileId = pointer["m_FileID"].AsInt, pathId = pointer["m_PathID"].AsLong }).ToArray()
                });
            }
            File.WriteAllText(output, JsonSerializer.Serialize(new { externalFiles = file.file.Metadata.Externals.Count, shaders }, new JsonSerializerOptions { WriteIndented = true }));
        }
        finally { manager.UnloadAll(); }
    }

    private static void Build(string version, string directory, string label, string fallback)
    {
        byte[] bytes = ShaderBundleBuilder.Build(version, "RuntimeBundles/FallbackProbe-" + label, new ShaderDefinition
        {
            Lod = 600,
            Passes = new[] { new ShaderPass { Source = Source } }
        });
        AssetsManager manager = new();
        try
        {
            using MemoryStream input = new(bytes);
            BundleFileInstance bundle = manager.LoadBundleFile(input, "probe.bundle");
            AssetsFileInstance file = manager.LoadAssetsFileFromBundle(bundle, 0, false);
            AssetFileInfo info = file.file.GetAssetsOfType(48).Single();
            AssetTypeValueField shader = manager.GetBaseField(file, info);
            if (file.file.Metadata.Externals.Count != 0 || shader["m_Dependencies"]["Array"].Children.Count != 0 ||
                shader["m_ParsedForm"]["m_Dependencies"]["Array"].Children.Count != 0)
                throw new Exception("Fallback probes must not contain dependency references.");
            byte[] original = shader.WriteToByteArray();
            shader["m_ParsedForm"]["m_FallbackName"].AsString = fallback;
            byte[] modified = shader.WriteToByteArray();
            shader["m_ParsedForm"]["m_FallbackName"].AsString = "";
            if (!shader.WriteToByteArray().SequenceEqual(original)) throw new Exception("Probe changed more than m_FallbackName.");
            info.SetNewData(modified);
            using MemoryStream serialized = new();
            using AssetsFileWriter writer = new(serialized);
            file.file.Write(writer);
            bundle.file.BlockAndDirInfo.DirectoryInfos[0].SetNewData(serialized.ToArray());
            using AssetsFileWriter output = new(Path.Combine(directory, "fallback-name-" + label + ".bundle"));
            bundle.file.Write(output);
            Console.WriteLine("Fallback probe " + label + ": name='" + fallback + "', zero dependencies");
        }
        finally { manager.UnloadAll(); }
    }
}
