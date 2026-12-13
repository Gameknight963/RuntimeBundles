using AssetsTools.NET;
using AssetsTools.NET.Extra;
using RuntimeBundles;

internal static class ShaderLabFormatChecks
{
    internal static void Run(Action<bool, string> require)
    {
        string fixture = Path.Combine(AppContext.BaseDirectory, "ShaderLab", "ShaderLabReference.shader");
        string source = File.ReadAllText(fixture);
        ShaderLabShader shader = ShaderLab.ParseFile(fixture);
        require(shader.Name == "RuntimeBundles/ShaderLabReference", "ShaderLab name");
        require(shader.Definition.Passes.Length == 3 && shader.Definition.Properties.Length == 5, "ShaderLab properties and passes");
        require(shader.Definition.Passes[0].Cull == UnityEngine.Rendering.CullMode.Off && !shader.Definition.Passes[0].DepthWrite, "Inherited ShaderLab state");
        require(shader.Definition.Properties[1].Kind == ShaderPropertyKind.Range && shader.Definition.Properties[1].DefaultValue.z == 2, "ShaderLab range");
        require(shader.Definition.Properties[4].DefaultInteger == -7, "ShaderLab integer default");
        require(shader.Definition.Lod == 120 && shader.Definition.Tags["Queue"] == "Transparent+10", "ShaderLab tags and LOD");
        require(!typeof(ShaderLab).Assembly.GetReferencedAssemblies().Any(assembly => assembly.Name == "UnityShaderParser"), "Parser dependency is private");
        foreach (string version in new[] { "2021.3.35f1", "2022.3.62f3", "6000.3.4f1" })
        {
            byte[] bytes = ShaderBundleBuilder.Build(version, shader.Name, shader.Definition);
            using MemoryStream stream = new(bytes);
            AssetsManager manager = new();
            try
            {
                BundleFileInstance bundle = manager.LoadBundleFile(stream, "shaderlab.bundle");
                AssetsFileInstance file = manager.LoadAssetsFileFromBundle(bundle, 0, false);
                AssetTypeValueField asset = manager.GetBaseField(file, file.file.GetAssetsOfType(48).Single());
                AssetTypeValueField parsed = asset["m_ParsedForm"];
                AssetTypeValueField sub = parsed["m_SubShaders"]["Array"][0];
                require(sub["m_LOD"].AsInt == 120, "Serialized ShaderLab LOD");
                require(asset["stageCounts"]["Array"][0].AsUInt == 16, "Exclusive keyword variants and pass-specific keywords");
                require(sub["m_Passes"]["Array"][1]["m_State"]["stencilRef"]["val"].AsFloat == 3, "Serialized ShaderLab stencil");
                require(parsed["m_PropInfo"]["m_Props"]["Array"][2]["m_Flags"].AsUInt == 4, "ShaderLab property flags");
            }
            finally { manager.UnloadAll(); }
        }
        ShaderLabOptions options = new() { SourcePath = fixture };
        options.Includes["Includes/ShaderLabColors.hlsl"] = "float4 LabColor(float4 tint) { return tint; }";
        require(ShaderBundleBuilder.BuildShaderLab("2022.3.62f3", source, options).Length > 0, "Virtual includes");
        string conditionalInclude = source.Replace("#include \"Includes/ShaderLabColors.hlsl\"", "#if 0\n#include \"not-present.cginc\"\n#endif\n#include \"Includes/ShaderLabColors.hlsl\"");
        require(ShaderBundleBuilder.BuildShaderLab("2022.3.62f3", conditionalInclude, options).Length > 0, "Inactive includes are not opened");
        ShaderLabOptions defineOptions = new() { SourcePath = fixture };
        defineOptions.Defines["LAB_SCALE"] = "0.25";
        defineOptions.Includes["Includes/Nested/ColorScale.hlsl"] = "#ifndef LAB_SCALE\n#error Expected custom shader defines\n#endif";
        require(ShaderBundleBuilder.BuildShaderLab("2022.3.62f3", source, defineOptions).Length > 0, "Custom defines and nested virtual include override");
        Reject<ShaderCompilationException>(() => ShaderBundleBuilder.BuildShaderLab("2022.3.62f3", source), "ShaderLabOptions", require);
        Reject<FormatException>(() => ShaderLab.Parse("Shader { broken"), "", require);
        Reject<FormatException>(() => ShaderLab.Parse(source + " unexpected"), "after", require);
        Reject<NotSupportedException>(() => ShaderLab.Parse(source.Replace("Cull Off", "Cull [_Cull]")), "Material-controlled", require);
        Reject<NotSupportedException>(() => ShaderLab.Parse(source.Replace("ColorMask 0", "ColorMask RGBA 0")), "Separate render-target", require);
        Reject<NotSupportedException>(() => ShaderLab.Parse(source.Replace("Cull Off", "Blend 0 One Zero")), "Separate render-target", require);
        Reject<NotSupportedException>(() => ShaderLab.Parse(source.Replace("#pragma vertex Vert", "#pragma surface surf Standard")), "Surface", require);
        require(ShaderLab.Parse(source.Replace("Fallback Off", "Fallback \"Diffuse\"")).Definition.Fallback == "Diffuse", "ShaderLab fallback name");
        Reject<NotSupportedException>(() => ShaderLab.Parse("Shader \"grab\" { SubShader { GrabPass {} } }"), "GrabPass", require);
        Reject<NotSupportedException>(() => ShaderLab.Parse("Shader \"use\" { SubShader { UsePass \"Other/BASE\" } }"), "UsePass", require);
        Reject<NotSupportedException>(() => ShaderLab.Parse(source.Replace("#pragma target 4.0", "#pragma target 5.0")), "target", require);
        Reject<NotSupportedException>(() => ShaderLab.Parse(source.Replace("#pragma shader_feature EXTRA", "#pragma multi_compile_instancing")), "instancing", require);
        Reject<NotSupportedException>(() => ShaderLab.Parse(source.Replace("#pragma multi_compile _ RED BLUE", "#pragma shader_feature_local RED")), "local", require);
        Reject<NotSupportedException>(() => ShaderLab.Parse(source.Replace("#pragma target 4.0", "#pragma geometry Geom")), "geometry", require);
        Reject<NotSupportedException>(() => ShaderLab.Parse(source.Replace("#pragma target 4.0", "#if defined(RED)\n#pragma target 4.0\n#endif")), "Conditional", require);
        Reject<NotSupportedException>(() => ShaderLab.Parse(source.Replace("#pragma target 4.0", "#pragma only_renderers vulkan")), "excludes", require);
        ShaderLabShader alternate = ShaderLab.Parse(source.Replace("    Fallback Off", "    SubShader { Pass { HLSLPROGRAM\n#pragma vertex Vert\n#pragma fragment Frag\nfloat4 Vert(float4 p:POSITION):SV_POSITION{return p;}\nfloat4 Frag():SV_Target{return 1;}\nENDHLSL } }\n    Fallback Off"), new ShaderLabOptions { SubShaderIndex = 1 });
        require(alternate.Definition.Passes.Length == 1 && alternate.Definition.Keywords.Length == 0, "Explicit alternate SubShader selection");
        Reject<ArgumentOutOfRangeException>(() => ShaderLab.Parse(source, new ShaderLabOptions { SubShaderIndex = 3 }), "SubShader", require);
        string cgPath = Path.Combine(AppContext.BaseDirectory, "ShaderLab", "ShaderLabCg.shader");
        ShaderLabShader cg = ShaderLab.ParseFile(cgPath, new ShaderLabOptions
        {
            IncludeDirectories = new[] { "C:/Program Files/Unity/Hub/Editor/2022.3.62f3/Editor/Data/CGIncludes" }
        });
        require(ShaderBundleBuilder.Build("2022.3.62f3", cg.Name, cg.Definition).Length > 0, "CGPROGRAM with actual Unity includes");
    }

    private static void Reject<T>(Action action, string message, Action<bool, string> require) where T : Exception
    {
        try { action(); }
        catch (T error) { require(error.Message.Contains(message, StringComparison.OrdinalIgnoreCase), "ShaderLab diagnostic: " + message); return; }
        throw new Exception("Expected ShaderLab diagnostic " + typeof(T).Name + ": " + message);
    }
}
