using System;
using System.IO;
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
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("A Shader name is required.", nameof(name));
            TypeTreeType type = LoadSchema(unityVersion);
            byte[] vertex = D3DShaderCompiler.Compile(hlsl, vertexEntry, true);
            byte[] fragment = D3DShaderCompiler.Compile(hlsl, fragmentEntry, false);
            byte[] programs = BuildPrograms(vertex, fragment);
            byte[] compressed = LZ4Codec.Encode32(programs, 0, programs.Length);
            AssetTypeTemplateField template = new();
            template.FromTypeBlob(type.TypeBlob);
            AssetTypeValueField shader = ValueBuilder.DefaultValueFieldFromTemplate(template);
            shader["m_Name"].AsString = name;
            AssetTypeValueField parsed = shader["m_ParsedForm"];
            parsed["m_Name"].AsString = name;
            AssetTypeValueField subshader = Append(parsed["m_SubShaders"]);
            AssetTypeValueField pass = Append(subshader["m_Passes"]);
            if (!pass["m_EditorDataHash"].IsDummy) Append(pass["m_EditorDataHash"]);
            if (!pass["m_Platforms"].IsDummy) pass["m_Platforms"]["Array"].AsByteArray = new byte[] { 4 };
            ConfigureState(pass["m_State"]);
            pass["m_ProgramMask"].AsUInt = 6;
            ConfigureProgram(pass["progVertex"], 1, 15);
            ConfigureProgram(pass["progFragment"], 2, 17);
            Append(shader["platforms"]).AsUInt = 4;
            Append(Append(shader["offsets"])).AsUInt = 0;
            Append(Append(shader["compressedLengths"])).AsUInt = (uint)compressed.Length;
            Append(Append(shader["decompressedLengths"])).AsUInt = (uint)programs.Length;
            shader["compressedBlob"]["Array"].AsByteArray = compressed;
            Append(shader["stageCounts"]).AsUInt = 2;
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

        private static AssetTypeValueField Append(AssetTypeValueField vector)
        {
            AssetTypeValueField array = vector["Array"];
            AssetTypeValueField element = ValueBuilder.DefaultValueFieldFromArrayTemplate(array);
            array.Children.Add(element);
            return element;
        }

        private static void ConfigureProgram(AssetTypeValueField program, uint index, sbyte gpuType)
        {
            for (int platform = 0; platform < 4; platform++)
            {
                AssetTypeValueField variants = Append(program["m_PlayerSubPrograms"]);
                AssetTypeValueField parameters = Append(program["m_ParameterBlobIndices"]);
                if (platform != 3) continue;
                AssetTypeValueField variant = Append(variants);
                variant["m_BlobIndex"].AsUInt = index;
                variant["m_ShaderRequirements"].AsLong = 33;
                variant["m_GpuProgramType"].AsSByte = gpuType;
                Append(parameters).AsUInt = 0;
            }
        }

        private static void ConfigureState(AssetTypeValueField state)
        {
            InitializeNumericStates(state);
            for (int i = 0; i < 8; i++)
            {
                AssetTypeValueField blend = state["rtBlend" + i];
                blend["srcBlend"]["val"].AsFloat = 1;
                blend["srcBlendAlpha"]["val"].AsFloat = 1;
                blend["colMask"]["val"].AsFloat = 15;
            }
            state["zClip"]["val"].AsFloat = 1;
            state["zTest"]["val"].AsFloat = 8;
            foreach (string stencil in new[] { "stencilOp", "stencilOpFront", "stencilOpBack" })
                state[stencil]["comp"]["val"].AsFloat = 8;
            state["stencilReadMask"]["val"].AsFloat = 255;
            state["stencilWriteMask"]["val"].AsFloat = 255;
            if (!state["fogMode"].IsDummy) state["fogMode"].AsInt = -1;
        }

        private static void InitializeNumericStates(AssetTypeValueField field)
        {
            if (field.TypeName == "SerializedShaderFloatValue") field["name"].AsString = "<noninit>";
            foreach (AssetTypeValueField child in field.Children) InitializeNumericStates(child);
        }

        private static byte[] BuildPrograms(byte[] vertex, byte[] fragment)
        {
            byte[][] entries =
            {
                BundleWriter.Data(WriteEmptyParameters),
                BundleWriter.Data(writer => WriteProgram(writer, vertex, true)),
                BundleWriter.Data(writer => WriteProgram(writer, fragment, false))
            };
            return BundleWriter.Data(writer => WriteProgramTable(writer, entries));
        }

        private static void WriteEmptyParameters(AssetsFileWriter writer)
        {
            // Baked parameter record with no constants, textures, buffers, or samplers.
            writer.Write(ProgramVersion); writer.Write(1);
            for (int i = 0; i < 5; i++) writer.Write(0);
        }

        private static void WriteProgram(AssetsFileWriter writer, byte[] bytecode, bool vertex)
        {
            writer.Write(ProgramVersion); writer.Write(vertex ? 15 : 17);
            for (int i = 0; i < 5; i++) writer.Write(0);
            writer.Write(bytecode.Length + 38);
            // Native D3D11 program prefix for this serialization profile.
            writer.Write(2u); writer.Write((ushort)0); writer.Write(new byte[32]);
            writer.Write(bytecode); writer.Align();
            // POSITION0 maps to vertex input register 0; the fragment stage has no mesh inputs.
            writer.Write(vertex ? 1 : 0); writer.Write(vertex ? 1 : 0);
            if (vertex) { writer.Write(0); writer.Write(0); }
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
