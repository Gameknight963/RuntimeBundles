using System.Text;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using RuntimeBundles;

internal static class ComputeFormatChecks
{
    private const string Source = @"
float _Bias;
float4 _Tint;
int _Count;
float4x4 _Transform;
float4 _Values[2];
RWStructuredBuffer<float4> _Output : register(u2);
[numthreads(8, 2, 1)] void Fill(uint3 id : SV_DispatchThreadID) {
    if (id.x >= _Count) return;
    float4 value = mul(_Transform, _Tint + _Values[1]) + _Bias;
#ifdef DOUBLE
    value *= 2;
#endif
    _Output[id.x] = value;
}
[numthreads(1, 1, 1)] void Clear(uint3 id : SV_DispatchThreadID) { _Output[id.x] = 0; }
";

    internal static void Run(string directory, Action<bool, string> require)
    {
        foreach (string version in new[] { "2021.3.35f1", "2022.3.62f3", "6000.3.4f1" })
        {
            ComputeShaderDefinition definition = new() { Source = Source, Kernels = new[] { "Fill", "Clear" }, Keywords = new[] { "TRIPLE", "DOUBLE" } };
            byte[] bytes = ComputeShaderBundleBuilder.Build(version, "format-compute", definition);
            string path = Path.Combine(directory, version + "-compute.bundle");
            File.WriteAllBytes(path, bytes);
            Inspect(bytes, path, require);
        }
        Reject<ShaderCompilationException>(() => ComputeShaderBundleBuilder.Build("2022.3.62f3", "bad", "invalid hlsl"), require);
        Reject<ShaderCompilationException>(() => ComputeShaderBundleBuilder.Build("2022.3.62f3", "missing", Source), require);
        Reject<NotSupportedException>(() => ComputeShaderBundleBuilder.Build("2020.3.0f1", "old", Source, "Fill"), require);
        Reject<ArgumentException>(() => ComputeShaderBundleBuilder.Build("2022.3.62f3", "empty", ""), require);
        Reject<ArgumentException>(() => ComputeShaderBundleBuilder.Build("2022.3.62f3", "invalid", new ComputeShaderDefinition { Source = Source, Kernels = Array.Empty<string>() }), require);
        Reject<ArgumentException>(() => ComputeShaderBundleBuilder.Build("2022.3.62f3", "duplicate", new ComputeShaderDefinition { Source = Source, Kernels = new[] { "Fill", "Fill" } }), require);
        Reject<ArgumentException>(() => ComputeShaderBundleBuilder.Build("2022.3.62f3", "keyword", new ComputeShaderDefinition { Source = Source, Kernels = new[] { "Fill" }, Keywords = new[] { "bad name" } }), require);
        string append = "AppendStructuredBuffer<float> _Output; [numthreads(1,1,1)] void CSMain() { _Output.Append(1); }";
        Reject<NotSupportedException>(() => ComputeShaderBundleBuilder.Build("2022.3.62f3", "append", append), require);
    }

    private static void Inspect(byte[] bytes, string path, Action<bool, string> require)
    {
        AssetsManager manager = new();
        try
        {
            BundleFileInstance bundle = manager.LoadBundleFile(new MemoryStream(bytes), path);
            AssetsFileInstance file = manager.LoadAssetsFileFromBundle(bundle, 0, false);
            AssetTypeValueField shader = manager.GetBaseField(file, file.file.GetAssetsOfType(72).Single());
            require(shader["m_Name"].AsString == "format-compute", "ComputeShader name");
            AssetTypeValueField platforms = shader["variants"]["Array"];
            require(platforms.Children.Select(platform => platform["targetRenderer"].AsInt).SequenceEqual(new[] { 2, 18 }), "Compute D3D11/D3D12 platform records");
            foreach (AssetTypeValueField platform in platforms.Children)
            {
                require(platform["resourcesResolved"].AsBool, "Compute bindings resolved");
                require(platform["kernels"]["Array"].Children.Count == 2, "Multiple compute kernels");
                AssetTypeValueField parent = platform["kernels"]["Array"][0];
                require(parent["name"].AsString == "Fill", "Kernel order");
                AssetTypeValueField variants = parent[parent["variantMap"].IsDummy ? "variantIndices" : "variantMap"]["Array"];
                require(variants.Children.Select(pair => pair["first"].AsString).SequenceEqual(new[] { "", "DOUBLE", "DOUBLE TRIPLE", "TRIPLE" }), "Sorted keyword combinations");
                AssetTypeValueField first = parent["variantMap"].IsDummy ? parent["uniqueVariants"]["Array"][0] : variants[0]["second"];
                byte[] code = first["code"]["Array"].AsByteArray;
                require(Encoding.ASCII.GetString(code, 0, 4) == "DXBC", "Compute bytecode");
                require(first["threadGroupSize"]["Array"].Children.Select(size => size.AsUInt).SequenceEqual(new[] { 8u, 2u, 1u }), "Reflected thread-group dimensions");
                require(first["outBuffers"]["Array"][0]["name"].AsString == "_Output" && first["outBuffers"]["Array"][0]["bindPoint"].AsInt == 2, "Compute output register");
                uint index = first["cbVariantIndices"]["Array"][0].AsUInt;
                AssetTypeValueField buffer = platform["constantBuffers"]["Array"][(int)index];
                require(buffer["byteSize"].AsInt == 144, "Compute constant-buffer size");
                Dictionary<string, AssetTypeValueField> parameters = buffer["params"]["Array"].Children.ToDictionary(parameter => parameter["name"].AsString);
                require(parameters.Count == 5 && parameters["_Tint"]["offset"].AsUInt == 16 && parameters["_Count"]["offset"].AsUInt == 32, "Shader model 5 variable reflection");
                require(parameters["_Transform"]["rowCount"].AsUInt == 4 && parameters["_Transform"]["colCount"].AsUInt == 4, "Compute matrix metadata");
                require(parameters["_Values"]["arraySize"].AsUInt == 2 && parameters["_Values"]["offset"].AsUInt == 112, "Compute array metadata");
            }
        }
        finally { manager.UnloadAll(); }
    }

    private static void Reject<T>(Action action, Action<bool, string> require) where T : Exception
    {
        try { action(); }
        catch (T) { require(true, "Compute expected " + typeof(T).Name); return; }
        throw new Exception("Expected " + typeof(T).Name);
    }
}
