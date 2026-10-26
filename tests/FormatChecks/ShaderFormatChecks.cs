using System.Text;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using LZ4ps;
using RuntimeBundles;

internal static class ShaderFormatChecks
{
    private const string Source = @"
float4 Vert(float4 position : POSITION) : SV_POSITION { return float4(position.xy * 2.0 - 1.0, 0.0, 1.0); }
float4 Frag() : SV_Target { return float4(0.2, 0.7, 0.4, 1.0); }
";

    internal static void Run(string directory, Action<bool, string> require)
    {
        require(!typeof(ShaderBundleBuilder).Assembly.GetReferencedAssemblies().Any(assembly => assembly.Name == "AssetsTools.NET"), "Writer dependency is private");
        require(typeof(ShaderBundleBuilder).Assembly.GetType("AssetsTools.NET.AssetsFile")?.IsNotPublic == true, "Merged writer types are internal");
        foreach (string version in new[] { "2021.3.35f1", "2022.3.62f3", "6000.3.4f1" })
        {
            byte[] bytes = ShaderBundleBuilder.Build(version, "format-shader", Source);
            string path = Path.Combine(directory, version + "-shader.bundle");
            File.WriteAllBytes(path, bytes);
            byte[] green = Inspect(bytes, path, require);
            byte[] red = Inspect(ShaderBundleBuilder.Build(version, "format-shader", Source.Replace("0.2, 0.7, 0.4", "0.8, 0.1, 0.2")), path, require);
            require(!green.SequenceEqual(red), "Different HLSL must produce different GPU programs");
        }
        Reject<ShaderCompilationException>(() => ShaderBundleBuilder.Build("2022.3.62f3", "bad", "this is not HLSL"), require);
        Reject<ShaderCompilationException>(() => ShaderBundleBuilder.Build("2022.3.62f3", "missing-entry", Source, "MissingVertex"), require);
        Reject<NotSupportedException>(() => ShaderBundleBuilder.Build("2019.4.0f1", "unsupported", Source), require);
        Reject<ArgumentException>(() => ShaderBundleBuilder.Build("2022.3.62f3", "empty", ""), require);
        string uniform = "float4 Tint; " + Source.Replace("return float4(0.2, 0.7, 0.4, 1.0);", "return Tint;");
        require(ShaderBundleBuilder.Build("2022.3.62f3", "uniform", uniform).Length > 0, "Uniform bindings");
        string normal = Source.Replace("position : POSITION)", "position : POSITION, float3 normal : NORMAL)")
            .Replace("position.xy * 2.0", "(position.xy + normal.xy) * 2.0");
        require(ShaderBundleBuilder.Build("2022.3.62f3", "normal", normal).Length > 0, "Normal input");
        Reject<ArgumentException>(() => ShaderBundleBuilder.Build("2022.3.62f3", "no-passes", new ShaderDefinition()), require);
        Reject<ArgumentException>(() => ShaderBundleBuilder.Build("2022.3.62f3", "invalid-keyword", new ShaderDefinition { Keywords = new[] { "bad keyword" }, Passes = new[] { new ShaderPass { Source = Source } } }), require);
        Reject<ArgumentException>(() => ShaderBundleBuilder.Build("2022.3.62f3", "duplicate-keyword", new ShaderDefinition { Keywords = new[] { "RED", "RED" }, Passes = new[] { new ShaderPass { Source = Source } } }), require);
        Reject<ArgumentException>(() => ShaderBundleBuilder.Build("2022.3.62f3", "invalid-state", new ShaderDefinition { Passes = new[] { new ShaderPass { Source = Source, Cull = (UnityEngine.Rendering.CullMode)99 } } }), require);
        string buffer = "StructuredBuffer<float4> Values; " + Source.Replace("return float4(0.2, 0.7, 0.4, 1.0);", "return Values[0];");
        Reject<NotSupportedException>(() => ShaderBundleBuilder.Build("2022.3.62f3", "buffer", buffer), require);
        string vertexId = Source.Replace("float4 position : POSITION", "float4 position : POSITION, uint id : SV_VertexID").Replace("position.xy * 2.0", "(position.xy + id * 0.001) * 2.0");
        require(ShaderBundleBuilder.Build("2022.3.62f3", "vertex-id", vertexId).Length > 0, "System vertex inputs");
        byte[] custom = ShaderBundleBuilder.Build("2022.3.62f3", "custom-entry", Source.Replace("Vert(", "MyVertex("), "MyVertex");
        require(custom.Length > 0, "Custom vertex entry point");
        string conditionalConstant = @"
#ifdef RED
float4 _Red;
#define VALUE _Red
#else
float4 _Green;
#define VALUE _Green
#endif
" + Source.Replace("return float4(0.2, 0.7, 0.4, 1.0);", "return VALUE;");
        RejectVariantOverlap(conditionalConstant, require);
        string conditionalTexture = @"
#ifdef RED
Texture2D _Red : register(t0); SamplerState sampler_Red;
#define VALUE _Red.Sample(sampler_Red, float2(0.5,0.5))
#else
Texture2D _Green : register(t0); SamplerState sampler_Green;
#define VALUE _Green.Sample(sampler_Green, float2(0.5,0.5))
#endif
" + Source.Replace("return float4(0.2, 0.7, 0.4, 1.0);", "return VALUE;");
        RejectVariantOverlap(conditionalTexture, require);
    }

    private static void RejectVariantOverlap(string source, Action<bool, string> require)
    {
        ShaderDefinition definition = new() { Keywords = new[] { "RED" }, Passes = new[] { new ShaderPass { Source = source } } };
        Reject<NotSupportedException>(() => ShaderBundleBuilder.Build("2022.3.62f3", "conflicting-bindings", definition), require);
    }

    private static byte[] Inspect(byte[] bytes, string path, Action<bool, string> require)
    {
        AssetsManager manager = new();
        try
        {
            BundleFileInstance bundle = manager.LoadBundleFile(new MemoryStream(bytes), path);
            AssetsFileInstance file = manager.LoadAssetsFileFromBundle(bundle, 0, false);
            AssetTypeValueField shader = manager.GetBaseField(file, file.file.GetAssetsOfType(48).Single());
            require(shader["m_Name"].AsString == "format-shader", "Shader object name");
            require(shader["m_ParsedForm"]["m_Name"].AsString == "format-shader", "Parsed Shader name");
            require(shader["m_ShaderIsBaked"].AsBool && shader["platforms"]["Array"][0].AsUInt == 4, "Baked D3D11 Shader");
            AssetTypeValueField passes = shader["m_ParsedForm"]["m_SubShaders"]["Array"][0]["m_Passes"]["Array"];
            require(passes.Children.Count == 1 && passes[0]["m_ProgramMask"].AsUInt == 6, "One vertex/fragment pass");
            byte[] compressed = shader["compressedBlob"]["Array"].AsByteArray;
            int length = (int)shader["decompressedLengths"]["Array"][0]["Array"][0].AsUInt;
            byte[] programs = LZ4Codec.Decode32(compressed, 0, compressed.Length, length);
            require(BitConverter.ToInt32(programs, 0) == 4, "Parameter and stage program table");
            for (int stage = 1; stage <= 2; stage++)
            {
                int offset = BitConverter.ToInt32(programs, 4 + (stage * 2 - 1) * 12);
                require(BitConverter.ToInt32(programs, offset) == 202012090, "GPU program format version");
                require(BitConverter.ToInt32(programs, offset + 4) == (stage == 1 ? 15 : 17), "GPU program stage type");
                require(Encoding.ASCII.GetString(programs, offset + 70, 4) == "DXBC", "Compiled DirectX bytecode");
            }
            return programs;
        }
        finally { manager.UnloadAll(); }
    }

    private static void Reject<T>(Action action, Action<bool, string> require) where T : Exception
    {
        try { action(); }
        catch (T) { require(true, "Expected " + typeof(T).Name); return; }
        throw new Exception("Expected " + typeof(T).Name);
    }
}
