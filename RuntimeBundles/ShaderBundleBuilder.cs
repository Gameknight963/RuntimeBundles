using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using static RuntimeBundles.SerializedAssets;
using LZ4ps;

namespace RuntimeBundles
{
    public static class ShaderBundleBuilder
    {
        internal const string Address = "assets/runtime.shader";
        private const int ProgramVersion = 202012090;

        public static byte[] BuildShaderLab(string unityVersion, string source, ShaderLabOptions options = null)
        {
            ShaderLabShader shader = ShaderLab.Parse(source, options);
            return Build(unityVersion, shader.Name, shader.Definition);
        }

        public static byte[] Build(string unityVersion, string name, string hlsl, string vertexEntry = "Vert", string fragmentEntry = "Frag")
        {
            return Build(unityVersion, name, new ShaderDefinition
            {
                Passes = new[] { new ShaderPass { Source = hlsl, VertexEntry = vertexEntry, FragmentEntry = fragmentEntry } }
            });
        }

        public static byte[] Build(string unityVersion, string name, ShaderDefinition definition)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("A Shader name is required.", nameof(name));
            if (definition == null) throw new ArgumentNullException(nameof(definition));
            if (definition.Passes == null || definition.Passes.Length == 0) throw new ArgumentException("At least one pass is required.", nameof(definition));
            if (definition.Properties == null || definition.Keywords == null || definition.Tags == null) throw new ArgumentException("Properties, keywords, and tags are required.", nameof(definition));
            if (definition.Lod < 0) throw new ArgumentOutOfRangeException(nameof(definition), "LOD cannot be negative.");
            if (!string.IsNullOrEmpty(definition.Fallback) && (string.IsNullOrWhiteSpace(definition.Fallback) || definition.Fallback.IndexOf('\0') >= 0))
                throw new ArgumentException("Fallback must name a shader.", nameof(definition));
            if (definition.RenderQueue < -1 || definition.RenderQueue > 5000) throw new ArgumentOutOfRangeException(nameof(definition), "Render queue must be -1 or between 0 and 5000.");
            if (definition.Keywords.Length > 8) throw new ArgumentException("At most eight independent keywords are supported (256 variants per pass).", nameof(definition));
            HashSet<string> uniqueKeywords = new(StringComparer.Ordinal);
            foreach (string keyword in definition.Keywords)
                if (keyword == null || !Regex.IsMatch(keyword, "^[A-Za-z_][A-Za-z0-9_]*$") || !uniqueKeywords.Add(keyword))
                    throw new ArgumentException("Keywords must be unique HLSL identifiers.", nameof(definition));
            TypeTreeType type = LoadSchema(unityVersion, "Shader");
            List<byte[]> entries = new();
            AssetTypeTemplateField template = new();
            template.FromTypeBlob(type.TypeBlob);
            AssetTypeValueField shader = ValueBuilder.DefaultValueFieldFromTemplate(template);
            shader["m_Name"].AsString = name;
            AssetTypeValueField parsed = shader["m_ParsedForm"];
            parsed["m_Name"].AsString = name;
            parsed["m_FallbackName"].AsString = definition.Fallback ?? "";
            foreach (string keyword in definition.Keywords) Append(parsed["m_KeywordNames"]).AsString = keyword;
            parsed["m_KeywordFlags"]["Array"].AsByteArray = new byte[definition.Keywords.Length];
            HashSet<string> propertyNames = new(StringComparer.Ordinal);
            foreach (ShaderProperty property in definition.Properties)
            {
                if (property == null || string.IsNullOrWhiteSpace(property.Name)) throw new ArgumentException("Property names are required.", nameof(definition));
                if (!propertyNames.Add(property.Name) || !Enum.IsDefined(typeof(ShaderPropertyKind), property.Kind))
                    throw new ArgumentException("Properties need unique names and a supported kind.", nameof(definition));
                AssetTypeValueField field = Append(parsed["m_PropInfo"]["m_Props"]);
                field["m_Name"].AsString = property.Name;
                field["m_Description"].AsString = property.Description ?? property.Name;
                if (property.Attributes == null) throw new ArgumentException("Property attributes are required.", nameof(definition));
                foreach (string attribute in property.Attributes) Append(field["m_Attributes"]).AsString = attribute;
                field["m_Flags"].AsUInt = (uint)property.Flags;
                field["m_Type"].AsInt = (int)property.Kind;
                for (int i = 0; i < 4; i++) field["m_DefValue[" + i + "]"].AsFloat = property.DefaultValue[i];
                if (property.Kind == ShaderPropertyKind.Integer)
                    // Unity interprets the bits of this float storage as an integer.
                    field["m_DefValue[0]"].AsFloat = BitConverter.Int32BitsToSingle(property.DefaultInteger);
                field["m_DefTexture"]["m_DefaultName"].AsString = property.DefaultTexture;
                field["m_DefTexture"]["m_TexDim"].AsInt = property.Kind == ShaderPropertyKind.Texture ? (int)property.TextureDimension : 1;
            }
            AssetTypeValueField subshader = Append(parsed["m_SubShaders"]);
            WriteTags(subshader["m_Tags"], definition.Tags);
            subshader["m_LOD"].AsInt = definition.Lod;
            if (definition.RenderQueue >= 0)
            {
                // An explicit queue overrides a Queue tag supplied through ShaderLab.
                subshader["m_Tags"]["tags"]["Array"].Children.RemoveAll(pair => string.Equals(pair["first"].AsString, "QUEUE", StringComparison.OrdinalIgnoreCase));
                AssetTypeValueField tag = Append(subshader["m_Tags"]["tags"]);
                tag["first"].AsString = "QUEUE";
                int offset = definition.RenderQueue - 2000;
                tag["second"].AsString = "Geometry" + (offset >= 0 ? "+" : "") + offset;
            }
            int stageCount = 0;
            foreach (ShaderPass settings in definition.Passes)
            {
                if (settings == null) throw new ArgumentException("Passes cannot be null.", nameof(definition));
                if (string.IsNullOrWhiteSpace(settings.Source)) throw new ArgumentException("HLSL source is required.", nameof(definition));
                ValidateState(settings);
                int[] masks = settings.VariantMasks ?? AllVariants(definition.Keywords.Length);
                int activeKeywords = 0;
                foreach (int mask in masks) activeKeywords |= mask;
                stageCount += masks.Length * 2;
                AssetTypeValueField pass = Append(subshader["m_Passes"]);
                if (!pass["m_EditorDataHash"].IsDummy) Append(pass["m_EditorDataHash"]);
                if (!pass["m_Platforms"].IsDummy) pass["m_Platforms"]["Array"].AsByteArray = new byte[] { 4 };
                ConfigureState(pass["m_State"], settings);
                pass["m_Name"].AsString = settings.Name;
                pass["m_State"]["m_Name"].AsString = settings.Name;
                WriteTags(pass["m_Tags"], settings.Tags);
                WriteTags(pass["m_State"]["m_Tags"], settings.Tags);
                pass["m_ProgramMask"].AsUInt = 6;
                if (!pass["m_SerializedKeywordStateMask"].IsDummy)
                    for (int i = 0; i < definition.Keywords.Length; i++)
                        if ((activeKeywords & (1 << i)) != 0) Append(pass["m_SerializedKeywordStateMask"]).AsUShort = (ushort)i;
                Dictionary<string, int> names = new(StringComparer.Ordinal);
                AddStage(pass["progVertex"], settings, true, entries, names, definition.Keywords, masks, activeKeywords, unityVersion);
                AddStage(pass["progFragment"], settings, false, entries, names, definition.Keywords, masks, activeKeywords, unityVersion);
                List<string> sorted = new(names.Keys);
                sorted.Sort(StringComparer.Ordinal);
                foreach (string key in sorted)
                {
                    AssetTypeValueField pair = Append(pass["m_NameIndices"]);
                    pair["first"].AsString = key; pair["second"].AsInt = names[key];
                }
            }
            byte[] programs = BundleWriter.Data(writer => WriteProgramTable(writer, entries.ToArray()));
            byte[] compressed = LZ4Codec.Encode32(programs, 0, programs.Length);
            Append(shader["platforms"]).AsUInt = 4;
            Append(Append(shader["offsets"])).AsUInt = 0;
            Append(Append(shader["compressedLengths"])).AsUInt = (uint)compressed.Length;
            Append(Append(shader["decompressedLengths"])).AsUInt = (uint)programs.Length;
            shader["compressedBlob"]["Array"].AsByteArray = compressed;
            Append(shader["stageCounts"]).AsUInt = (uint)stageCount;
            // Unbaked shaders resolve fallback names against loaded shaders at runtime.
            shader["m_ShaderIsBaked"].AsBool = string.IsNullOrEmpty(definition.Fallback);
            return BundleWriter.Build(unityVersion, "runtime-shader-" + Guid.NewGuid().ToString("N"),
                new[] { Address }, new[] { shader.WriteToByteArray() }, 48, type);
        }

        private static void AddStage(AssetTypeValueField program, ShaderPass settings, bool vertex, List<byte[]> entries, Dictionary<string, int> names,
            string[] keywords, int[] masks, int activeKeywords, string unityVersion)
        {
            for (int platform = 0; platform < 4; platform++)
            {
                Append(program["m_PlayerSubPrograms"]);
                Append(program["m_ParameterBlobIndices"]);
            }
            if (!program["m_SerializedKeywordStateMask"].IsDummy)
                for (int i = 0; i < keywords.Length; i++)
                    if ((activeKeywords & (1 << i)) != 0) Append(program["m_SerializedKeywordStateMask"]).AsUShort = (ushort)i;
            DxbcReflection common = null;
            foreach (int mask in masks)
            {
                List<string> enabled = new();
                StringBuilder source = new();
                if (settings.Context != null) WriteDefines(source, settings.Context, vertex, unityVersion);
                for (int i = 0; i < keywords.Length; i++)
                    if ((mask & (1 << i)) != 0) { enabled.Add(keywords[i]); source.Append("#define ").Append(keywords[i]).Append(" 1\n"); }
                source.Append("#line 1\n").Append(settings.Source);
                byte[] bytecode = D3DShaderCompiler.Compile(source.ToString(), vertex ? settings.VertexEntry : settings.FragmentEntry, vertex, settings.Context);
                DxbcReflection reflection = new(bytecode, vertex);
                uint parameters = (uint)entries.Count;
                entries.Add(BundleWriter.Data(reflection.WriteParameters));
                uint index = (uint)entries.Count;
                entries.Add(BundleWriter.Data(writer => WriteProgram(writer, bytecode, vertex, reflection, enabled)));
                AssetTypeValueField variant = Append(program["m_PlayerSubPrograms"]["Array"][3]);
                variant["m_BlobIndex"].AsUInt = index;
                variant["m_ShaderRequirements"].AsLong = 33;
                variant["m_GpuProgramType"].AsSByte = vertex ? (sbyte)15 : (sbyte)17;
                for (int i = 0; i < keywords.Length; i++)
                    if ((mask & (1 << i)) != 0) Append(variant["m_KeywordIndices"]).AsUShort = (ushort)i;
                Append(program["m_ParameterBlobIndices"]["Array"][3]).AsUInt = parameters;
                if (common == null) common = reflection;
                else common.Merge(reflection);
            }
            common.WriteCommon(program["m_CommonParameters"], names);
        }

        private static void ConfigureState(AssetTypeValueField state, ShaderPass settings)
        {
            InitializeNumericStates(state);
            for (int i = 0; i < 8; i++)
            {
                AssetTypeValueField blend = state["rtBlend" + i];
                blend["srcBlend"]["val"].AsFloat = (float)settings.SourceBlend;
                blend["destBlend"]["val"].AsFloat = (float)settings.DestinationBlend;
                blend["destBlendAlpha"]["val"].AsFloat = (float)settings.DestinationAlphaBlend;
                blend["blendOp"]["val"].AsFloat = (float)settings.BlendOperation;
                blend["blendOpAlpha"]["val"].AsFloat = (float)(settings.AlphaBlendOperation ?? settings.BlendOperation);
                blend["srcBlendAlpha"]["val"].AsFloat = (float)settings.SourceAlphaBlend;
                blend["colMask"]["val"].AsFloat = (float)settings.ColorMask;
            }
            state["zClip"]["val"].AsFloat = settings.DepthClip ? 1 : 0;
            state["zTest"]["val"].AsFloat = (float)settings.DepthTest;
            state["zWrite"]["val"].AsFloat = settings.DepthWrite ? 1 : 0;
            state["culling"]["val"].AsFloat = (float)settings.Cull;
            state["offsetFactor"]["val"].AsFloat = settings.OffsetFactor;
            state["offsetUnits"]["val"].AsFloat = settings.OffsetUnits;
            state["alphaToMask"]["val"].AsFloat = settings.AlphaToMask ? 1 : 0;
            ShaderStencil stencil = settings.Stencil;
            WriteStencil(state["stencilOp"], stencil.FrontComparison, stencil.FrontPass, stencil.FrontFail, stencil.FrontDepthFail);
            WriteStencil(state["stencilOpFront"], stencil.FrontComparison, stencil.FrontPass, stencil.FrontFail, stencil.FrontDepthFail);
            WriteStencil(state["stencilOpBack"], stencil.BackComparison, stencil.BackPass, stencil.BackFail, stencil.BackDepthFail);
            state["stencilReadMask"]["val"].AsFloat = stencil.ReadMask;
            state["stencilWriteMask"]["val"].AsFloat = stencil.WriteMask;
            state["stencilRef"]["val"].AsFloat = stencil.Reference;
            if (!state["fogMode"].IsDummy) state["fogMode"].AsInt = -1;
        }

        private static void ValidateState(ShaderPass settings)
        {
            if (settings.Tags == null || settings.Stencil == null) throw new ArgumentException("Pass tags and stencil state are required.", nameof(settings));
            if (!Enum.IsDefined(settings.Cull.GetType(), settings.Cull) ||
                !Enum.IsDefined(settings.DepthTest.GetType(), settings.DepthTest) || settings.DepthTest == UnityEngine.Rendering.CompareFunction.Disabled ||
                !Enum.IsDefined(settings.SourceBlend.GetType(), settings.SourceBlend) ||
                !Enum.IsDefined(settings.DestinationBlend.GetType(), settings.DestinationBlend) ||
                !Enum.IsDefined(settings.SourceAlphaBlend.GetType(), settings.SourceAlphaBlend) ||
                !Enum.IsDefined(settings.DestinationAlphaBlend.GetType(), settings.DestinationAlphaBlend) ||
                !Enum.IsDefined(settings.BlendOperation.GetType(), settings.BlendOperation) ||
                (int)settings.BlendOperation > 4 || (settings.AlphaBlendOperation.HasValue && ((int)settings.AlphaBlendOperation.Value < 0 || (int)settings.AlphaBlendOperation.Value > 4)) ||
                float.IsNaN(settings.OffsetFactor) || float.IsInfinity(settings.OffsetFactor) || float.IsNaN(settings.OffsetUnits) || float.IsInfinity(settings.OffsetUnits) ||
                ((int)settings.ColorMask & ~15) != 0)
                throw new ArgumentException("Invalid or unsupported render state.", nameof(settings));
            ShaderStencil stencil = settings.Stencil;
            if (!Enum.IsDefined(typeof(UnityEngine.Rendering.CompareFunction), stencil.FrontComparison) ||
                !Enum.IsDefined(typeof(UnityEngine.Rendering.CompareFunction), stencil.BackComparison)) throw new ArgumentException("Invalid stencil comparison.");
            foreach (UnityEngine.Rendering.StencilOp operation in new[] { stencil.FrontPass, stencil.FrontFail, stencil.FrontDepthFail, stencil.BackPass, stencil.BackFail, stencil.BackDepthFail })
                if (!Enum.IsDefined(typeof(UnityEngine.Rendering.StencilOp), operation)) throw new ArgumentException("Invalid stencil operation.");
        }

        private static void WriteStencil(AssetTypeValueField field, UnityEngine.Rendering.CompareFunction compare,
            UnityEngine.Rendering.StencilOp pass, UnityEngine.Rendering.StencilOp fail, UnityEngine.Rendering.StencilOp depthFail)
        {
            field["comp"]["val"].AsFloat = (float)compare;
            field["pass"]["val"].AsFloat = (float)pass;
            field["fail"]["val"].AsFloat = (float)fail;
            field["zFail"]["val"].AsFloat = (float)depthFail;
        }

        private static void WriteTags(AssetTypeValueField field, Dictionary<string, string> tags)
        {
            foreach (KeyValuePair<string, string> tag in tags)
            {
                if (string.IsNullOrWhiteSpace(tag.Key) || tag.Value == null) throw new ArgumentException("Shader tags need names and values.");
                AssetTypeValueField pair = Append(field["tags"]);
                pair["first"].AsString = tag.Key.ToUpperInvariant(); pair["second"].AsString = tag.Value;
            }
        }

        private static int[] AllVariants(int count)
        {
            int[] masks = new int[1 << count];
            for (int i = 0; i < masks.Length; i++) masks[i] = i;
            return masks;
        }

        private static void WriteDefines(StringBuilder source, ShaderSourceContext context, bool vertex, string unityVersion)
        {
            foreach (KeyValuePair<string, string> define in context.Options.Defines)
            {
                if (!Regex.IsMatch(define.Key, @"^[A-Za-z_][A-Za-z0-9_]*$") || define.Value == null || define.Value.IndexOfAny(new[] { '\r', '\n' }) >= 0)
                    throw new ArgumentException("Shader defines need HLSL identifiers and single-line values.");
                source.Append("#define ").Append(define.Key).Append(' ').Append(define.Value).Append('\n');
            }
            string[] version = unityVersion.Split('.');
            int number = int.Parse(version[0], System.Globalization.CultureInfo.InvariantCulture) * 100 + int.Parse(version[1], System.Globalization.CultureInfo.InvariantCulture) * 10;
            source.Append("#ifndef UNITY_VERSION\n#define UNITY_VERSION ").Append(number).Append("\n#endif\n");
            source.Append("#define SHADER_API_D3D11 1\n#define SHADER_TARGET ").Append(context.Target).Append('\n');
            source.Append(vertex ? "#define SHADER_STAGE_VERTEX 1\n" : "#define SHADER_STAGE_FRAGMENT 1\n");
        }

        private static void InitializeNumericStates(AssetTypeValueField field)
        {
            if (field.TypeName == "SerializedShaderFloatValue") field["name"].AsString = "<noninit>";
            foreach (AssetTypeValueField child in field.Children) InitializeNumericStates(child);
        }

        private static void WriteProgram(AssetsFileWriter writer, byte[] bytecode, bool vertex, DxbcReflection reflection, List<string> keywords)
        {
            writer.Write(ProgramVersion); writer.Write(vertex ? 15 : 17);
            for (int i = 0; i < 4; i++) writer.Write(0);
            writer.Write(keywords.Count);
            foreach (string keyword in keywords) BundleWriter.String(writer, keyword);
            writer.Write(bytecode.Length + 38);
            // Native D3D11 program prefix for this serialization profile.
            reflection.WriteD3DHeader(writer);
            writer.Write(bytecode); writer.Align();
            reflection.WriteChannels(writer);
        }

        private static void WriteProgramTable(AssetsFileWriter writer, byte[][] entries)
        {
            writer.Write(entries.Length);
            int offset = 4 + entries.Length * 12;
            foreach (byte[] entry in entries)
            {
                writer.Write(offset); writer.Write(entry.Length); writer.Write(0);
                offset += entry.Length;
            }
            foreach (byte[] entry in entries) writer.Write(entry);
        }
    }
}
