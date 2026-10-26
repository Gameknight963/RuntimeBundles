using System;
using System.IO;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using LZ4ps;

namespace RuntimeBundles
{
    public static class ShaderBundleBuilder
    {
        internal const string Address = "assets/runtime.shader";
        private const int ProgramVersion = 202012090;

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
            if (definition.Properties == null || definition.Keywords == null) throw new ArgumentException("Property and keyword arrays are required.", nameof(definition));
            if (definition.RenderQueue < -1 || definition.RenderQueue > 5000) throw new ArgumentOutOfRangeException(nameof(definition), "Render queue must be -1 or between 0 and 5000.");
            if (definition.Keywords.Length > 8) throw new ArgumentException("At most eight independent keywords are supported (256 variants per pass).", nameof(definition));
            HashSet<string> uniqueKeywords = new(StringComparer.Ordinal);
            foreach (string keyword in definition.Keywords)
                if (keyword == null || !Regex.IsMatch(keyword, "^[A-Za-z_][A-Za-z0-9_]*$") || !uniqueKeywords.Add(keyword))
                    throw new ArgumentException("Keywords must be unique HLSL identifiers.", nameof(definition));
            TypeTreeType type = LoadSchema(unityVersion);
            List<byte[]> entries = new();
            AssetTypeTemplateField template = new();
            template.FromTypeBlob(type.TypeBlob);
            AssetTypeValueField shader = ValueBuilder.DefaultValueFieldFromTemplate(template);
            shader["m_Name"].AsString = name;
            AssetTypeValueField parsed = shader["m_ParsedForm"];
            parsed["m_Name"].AsString = name;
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
                field["m_Description"].AsString = property.Name;
                field["m_Type"].AsInt = (int)property.Kind;
                for (int i = 0; i < 4; i++) field["m_DefValue[" + i + "]"].AsFloat = property.DefaultValue[i];
                field["m_DefTexture"]["m_DefaultName"].AsString = property.DefaultTexture;
                field["m_DefTexture"]["m_TexDim"].AsInt = property.Kind == ShaderPropertyKind.Texture ? (int)property.TextureDimension : 1;
            }
            AssetTypeValueField subshader = Append(parsed["m_SubShaders"]);
            if (definition.RenderQueue >= 0)
            {
                AssetTypeValueField tag = Append(subshader["m_Tags"]["tags"]);
                tag["first"].AsString = "QUEUE";
                int offset = definition.RenderQueue - 2000;
                tag["second"].AsString = "Geometry" + (offset >= 0 ? "+" : "") + offset;
            }
            foreach (ShaderPass settings in definition.Passes)
            {
                if (settings == null) throw new ArgumentException("Passes cannot be null.", nameof(definition));
                if (string.IsNullOrWhiteSpace(settings.Source)) throw new ArgumentException("HLSL source is required.", nameof(definition));
                ValidateState(settings);
                AssetTypeValueField pass = Append(subshader["m_Passes"]);
                if (!pass["m_EditorDataHash"].IsDummy) Append(pass["m_EditorDataHash"]);
                if (!pass["m_Platforms"].IsDummy) pass["m_Platforms"]["Array"].AsByteArray = new byte[] { 4 };
                ConfigureState(pass["m_State"], settings);
                pass["m_Name"].AsString = settings.Name;
                pass["m_State"]["m_Name"].AsString = settings.Name;
                pass["m_ProgramMask"].AsUInt = 6;
                if (!pass["m_SerializedKeywordStateMask"].IsDummy)
                    for (int i = 0; i < definition.Keywords.Length; i++) Append(pass["m_SerializedKeywordStateMask"]).AsUShort = (ushort)i;
                Dictionary<string, int> names = new(StringComparer.Ordinal);
                AddStage(pass["progVertex"], settings, true, entries, names, definition.Keywords);
                AddStage(pass["progFragment"], settings, false, entries, names, definition.Keywords);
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
            Append(shader["stageCounts"]).AsUInt = (uint)(definition.Passes.Length * 2 * (1 << definition.Keywords.Length));
            shader["m_ShaderIsBaked"].AsBool = true;
            return BundleWriter.Build(unityVersion, "runtime-shader-" + Guid.NewGuid().ToString("N"),
                new[] { Address }, new[] { shader.WriteToByteArray() }, 48, type);
        }

        private static TypeTreeType LoadSchema(string version)
        {
            if (string.IsNullOrWhiteSpace(version)) throw new ArgumentException("Unity version is required.", nameof(version));
            string[] parts = version.Split('.');
            string profile = parts.Length >= 2 ? parts[0] + "." + parts[1] : "";
            if (profile != "2021.3" && profile != "2022.3" && profile != "6000.3")
                throw new NotSupportedException("No Shader serialization profile for Unity " + version + ".");
            // These resources contain type definitions only, with no Shader objects or compiled code.
            using Stream stream = typeof(ShaderBundleBuilder).Assembly.GetManifestResourceStream("RuntimeBundles.Schemas.Shader-" + profile + ".bin")
                ?? throw new InvalidOperationException("Missing embedded Shader schema.");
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

        private static void AddStage(AssetTypeValueField program, ShaderPass settings, bool vertex, List<byte[]> entries, Dictionary<string, int> names, string[] keywords)
        {
            for (int platform = 0; platform < 4; platform++)
            {
                Append(program["m_PlayerSubPrograms"]);
                Append(program["m_ParameterBlobIndices"]);
            }
            if (!program["m_SerializedKeywordStateMask"].IsDummy)
                for (int i = 0; i < keywords.Length; i++) Append(program["m_SerializedKeywordStateMask"]).AsUShort = (ushort)i;
            DxbcReflection common = null;
            for (int mask = 0; mask < (1 << keywords.Length); mask++)
            {
                List<string> enabled = new();
                StringBuilder source = new();
                for (int i = 0; i < keywords.Length; i++)
                    if ((mask & (1 << i)) != 0) { enabled.Add(keywords[i]); source.Append("#define ").Append(keywords[i]).Append(" 1\n"); }
                source.Append("#line 1\n").Append(settings.Source);
                byte[] bytecode = D3DShaderCompiler.Compile(source.ToString(), vertex ? settings.VertexEntry : settings.FragmentEntry, vertex);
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
                blend["blendOpAlpha"]["val"].AsFloat = (float)settings.BlendOperation;
                blend["srcBlendAlpha"]["val"].AsFloat = (float)settings.SourceAlphaBlend;
                blend["colMask"]["val"].AsFloat = (float)settings.ColorMask;
            }
            state["zClip"]["val"].AsFloat = 1;
            state["zTest"]["val"].AsFloat = (float)settings.DepthTest;
            state["zWrite"]["val"].AsFloat = settings.DepthWrite ? 1 : 0;
            state["culling"]["val"].AsFloat = (float)settings.Cull;
            foreach (string stencil in new[] { "stencilOp", "stencilOpFront", "stencilOpBack" })
                state[stencil]["comp"]["val"].AsFloat = 8;
            state["stencilReadMask"]["val"].AsFloat = 255;
            state["stencilWriteMask"]["val"].AsFloat = 255;
            if (!state["fogMode"].IsDummy) state["fogMode"].AsInt = -1;
        }

        private static void ValidateState(ShaderPass settings)
        {
            if (!Enum.IsDefined(settings.Cull.GetType(), settings.Cull) ||
                !Enum.IsDefined(settings.DepthTest.GetType(), settings.DepthTest) || settings.DepthTest == UnityEngine.Rendering.CompareFunction.Disabled ||
                !Enum.IsDefined(settings.SourceBlend.GetType(), settings.SourceBlend) ||
                !Enum.IsDefined(settings.DestinationBlend.GetType(), settings.DestinationBlend) ||
                !Enum.IsDefined(settings.SourceAlphaBlend.GetType(), settings.SourceAlphaBlend) ||
                !Enum.IsDefined(settings.DestinationAlphaBlend.GetType(), settings.DestinationAlphaBlend) ||
                !Enum.IsDefined(settings.BlendOperation.GetType(), settings.BlendOperation) ||
                (int)settings.BlendOperation > 4 || ((int)settings.ColorMask & ~15) != 0)
                throw new ArgumentException("Invalid or unsupported render state.", nameof(settings));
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
