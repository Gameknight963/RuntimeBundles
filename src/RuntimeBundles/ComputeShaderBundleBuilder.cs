using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using static RuntimeBundles.SerializedAssets;

namespace RuntimeBundles
{
    public static class ComputeShaderBundleBuilder
    {
        internal const string Address = "assets/runtime.compute";

        public static byte[] Build(string unityVersion, string name, string hlsl, string kernel = "CSMain")
        {
            return Build(unityVersion, name, new ComputeShaderDefinition { Source = hlsl, Kernels = new[] { kernel } });
        }

        public static byte[] Build(string unityVersion, string name, ComputeShaderDefinition definition)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("A ComputeShader name is required.", nameof(name));
            if (definition == null) throw new ArgumentNullException(nameof(definition));
            if (string.IsNullOrWhiteSpace(definition.Source)) throw new ArgumentException("HLSL source is required.", nameof(definition));
            ValidateNames(definition.Kernels, "kernel", 128, false);
            ValidateNames(definition.Keywords, "keyword", 8, true);
            TypeTreeType type = LoadSchema(unityVersion, "ComputeShader");
            AssetTypeTemplateField template = new();
            template.FromTypeBlob(type.TypeBlob);
            AssetTypeValueField shader = ValueBuilder.DefaultValueFieldFromTemplate(template);
            shader["m_Name"].AsString = name;
            // Compile once; both Direct3D backends consume DXBC in these profiles.
            List<CompiledKernel> kernels = Compile(definition);
            foreach (int renderer in new[] { 2, 18 })
            {
                AssetTypeValueField platform = Append(shader["variants"]);
                platform["targetRenderer"].AsInt = renderer;
                platform["resourcesResolved"].AsBool = true;
                Dictionary<string, uint> buffers = new(StringComparer.Ordinal);
                foreach (string entry in definition.Kernels)
                {
                    AssetTypeValueField parent = Append(platform["kernels"]);
                    parent["name"].AsString = entry;
                    foreach (string keyword in definition.Keywords) Append(parent["globalKeywords"]).AsString = keyword;
                    foreach (CompiledKernel compiled in kernels)
                    {
                        if (compiled.Entry != entry) continue;
                        AssetTypeValueField kernel;
                        if (!parent["variantMap"].IsDummy)
                        {
                            AssetTypeValueField pair = Append(parent["variantMap"]);
                            pair["first"].AsString = compiled.Keywords;
                            kernel = pair["second"];
                        }
                        else
                        {
                            AssetTypeValueField pair = Append(parent["variantIndices"]);
                            pair["first"].AsString = compiled.Keywords;
                            pair["second"].AsUInt = (uint)parent["uniqueVariants"]["Array"].Children.Count;
                            kernel = Append(parent["uniqueVariants"]);
                        }
                        WriteKernel(platform, kernel, compiled, buffers);
                    }
                }
            }
            return BundleWriter.Build(unityVersion, "runtime-compute-" + Guid.NewGuid().ToString("N"),
                new[] { Address }, new[] { shader.WriteToByteArray() }, 72, type);
        }

        private sealed class CompiledKernel
        {
            internal string Entry, Keywords;
            internal byte[] Bytecode;
            internal DxbcReflection Reflection;
        }

        private static List<CompiledKernel> Compile(ComputeShaderDefinition definition)
        {
            List<CompiledKernel> kernels = new();
            foreach (string entry in definition.Kernels)
            {
                for (int mask = 0; mask < (1 << definition.Keywords.Length); mask++)
                {
                    List<string> enabled = new();
                    StringBuilder source = new();
                    for (int i = 0; i < definition.Keywords.Length; i++)
                        if ((mask & (1 << i)) != 0)
                        {
                            enabled.Add(definition.Keywords[i]);
                            source.Append("#define ").Append(definition.Keywords[i]).Append(" 1\n");
                        }
                    enabled.Sort(StringComparer.Ordinal);
                    source.Append("#line 1\n").Append(definition.Source);
                    byte[] bytecode = D3DShaderCompiler.Compile(source.ToString(), entry, "cs_5_0");
                    kernels.Add(new CompiledKernel { Entry = entry, Keywords = string.Join(" ", enabled),
                        Bytecode = bytecode, Reflection = new DxbcReflection(bytecode, false, true) });
                }
            }
            kernels.Sort(CompareKernels);
            return kernels;
        }

        private static int CompareKernels(CompiledKernel left, CompiledKernel right)
        { return StringComparer.Ordinal.Compare(left.Keywords, right.Keywords); }

        private static void ValidateNames(string[] names, string kind, int maximum, bool allowEmpty)
        {
            if (names == null || names.Length > maximum || (!allowEmpty && names.Length == 0))
                throw new ArgumentException("Provide " + (allowEmpty ? "up to " : "between one and ") + maximum + " " + kind + " names.");
            HashSet<string> seen = new(StringComparer.Ordinal);
            foreach (string name in names)
                if (name == null || !Regex.IsMatch(name, "^[A-Za-z_][A-Za-z0-9_]*$") || !seen.Add(name))
                    throw new ArgumentException("Each " + kind + " must be a unique HLSL identifier.");
        }

        private static void WriteKernel(AssetTypeValueField platform, AssetTypeValueField kernel, CompiledKernel compiled, Dictionary<string, uint> buffers)
        {
            kernel["code"]["Array"].AsByteArray = compiled.Bytecode;
            kernel["requirements"].AsLong = 16385;
            foreach (uint size in compiled.Reflection.ThreadGroupSize) Append(kernel["threadGroupSize"]).AsUInt = size;
            foreach (DxbcReflection.Buffer buffer in compiled.Reflection.Buffers)
            {
                uint index = WriteBuffer(platform, buffer, buffers);
                Append(kernel["cbVariantIndices"]).AsUInt = index;
                WriteResource(kernel["cbs"], buffer.Name, buffer.Slot);
            }
            foreach (DxbcReflection.Resource resource in compiled.Reflection.Resources)
                WriteResource(kernel[resource.Writable ? "outBuffers" : "inBuffers"], resource.Name, resource.Slot);
            foreach (DxbcReflection.Texture texture in compiled.Reflection.Textures)
                WriteResource(kernel[texture.Writable ? "outBuffers" : "textures"], texture.Name, texture.Slot, texture.Sampler, texture.Dimension);
        }

        private static uint WriteBuffer(AssetTypeValueField platform, DxbcReflection.Buffer buffer, Dictionary<string, uint> buffers)
        {
            AssetTypeValueField array = platform["constantBuffers"]["Array"];
            AssetTypeValueField field = ValueBuilder.DefaultValueFieldFromArrayTemplate(array);
            field["name"].AsString = buffer.Name;
            field["byteSize"].AsInt = buffer.Size;
            foreach (DxbcReflection.Constant constant in buffer.Constants)
            {
                AssetTypeValueField parameter = Append(field["params"]);
                parameter["name"].AsString = constant.Name;
                parameter["type"].AsInt = constant.Type;
                parameter["offset"].AsUInt = (uint)constant.Offset;
                parameter["arraySize"].AsUInt = (uint)constant.ArraySize;
                parameter["rowCount"].AsUInt = (uint)constant.Rows;
                parameter["colCount"].AsUInt = (uint)constant.Columns;
            }
            string key = Convert.ToBase64String(field.WriteToByteArray());
            if (buffers.TryGetValue(key, out uint index)) return index;
            index = (uint)array.Children.Count;
            buffers.Add(key, index);
            array.Children.Add(field);
            return index;
        }

        private static void WriteResource(AssetTypeValueField vector, string name, int slot, int sampler = -1, int dimension = -1)
        {
            AssetTypeValueField resource = Append(vector);
            resource["name"].AsString = name;
            resource["bindPoint"].AsInt = slot;
            resource["samplerBindPoint"].AsInt = sampler;
            resource["texDimension"].AsInt = dimension;
        }
    }
}
