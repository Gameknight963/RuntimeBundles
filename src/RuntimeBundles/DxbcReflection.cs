using System;
using System.Collections.Generic;
using System.Text;
using AssetsTools.NET;

namespace RuntimeBundles
{
    internal sealed class DxbcReflection
    {
        internal sealed class Constant
        {
            internal string Name;
            internal int Offset, Type, Rows, Columns, ArraySize, ByteSize;
            internal bool Matrix;
        }

        internal sealed class Buffer
        {
            internal string Name;
            internal int Size, Slot;
            internal readonly List<Constant> Constants = new();
        }

        internal sealed class Texture
        {
            internal string Name;
            internal int Slot, Sampler = -1, Dimension;
            internal bool Writable;
        }

        internal sealed class Resource
        {
            internal string Name;
            internal int Slot;
            internal bool Writable;
        }

        internal readonly List<Buffer> Buffers = new();
        internal readonly List<Texture> Textures = new();
        internal readonly List<int> Channels = new();
        internal readonly List<Resource> Resources = new();
        internal readonly uint[] ThreadGroupSize = new uint[3];
        private readonly byte[] bytes;
        private readonly bool compute;

        internal DxbcReflection(byte[] bytecode, bool vertex, bool compute = false)
        {
            bytes = bytecode;
            this.compute = compute;
            int count = Int(28);
            for (int i = 0; i < count; i++)
            {
                int chunk = Int(32 + i * 4);
                string kind = Encoding.ASCII.GetString(bytes, chunk, 4);
                if (kind == "RDEF") ReadResources(chunk + 8);
                if (kind == "ISGN" && vertex) ReadInputs(chunk + 8);
                if (kind == "SHEX" && compute) ReadThreadGroupSize(chunk + 8, Int(chunk + 4));
            }
            if (compute && (ThreadGroupSize[0] == 0 || ThreadGroupSize[1] == 0 || ThreadGroupSize[2] == 0))
                throw new InvalidOperationException("Compiled kernel has no thread-group declaration.");
        }

        private int Int(int offset) { return checked((int)BitConverter.ToUInt32(bytes, offset)); }
        private int Short(int offset) { return BitConverter.ToUInt16(bytes, offset); }
        private string Name(int start, int offset)
        {
            int first = start + Int(offset);
            int end = Array.IndexOf(bytes, (byte)0, first);
            return Encoding.ASCII.GetString(bytes, first, end - first);
        }

        private void ReadResources(int start)
        {
            Dictionary<string, int> buffers = new(StringComparer.Ordinal);
            Dictionary<string, int> samplers = new(StringComparer.Ordinal);
            for (int i = 0; i < Int(start + 8); i++)
            {
                int record = start + Int(start + 12) + i * 32;
                string name = Name(start, record);
                int kind = Int(record + 4), slot = Int(record + 20);
                if (Int(record + 24) != 1) throw new NotSupportedException("Resource arrays are not supported: " + name);
                if (kind == 0) buffers.Add(name, slot);
                else if (kind == 3) samplers.Add(name, slot);
                else if (kind == 2 || (compute && kind == 4))
                {
                    int dimension = Int(record + 12);
                    if (compute && dimension == 1)
                    {
                        Resources.Add(new Resource { Name = name, Slot = slot, Writable = kind == 4 });
                        continue;
                    }
                    int unityDimension = dimension == 4 ? 2 : dimension == 8 ? 3 : dimension == 9 ? 4 : dimension == 5 ? 5 : dimension == 10 ? 6 : 0;
                    if (unityDimension == 0) throw new NotSupportedException("Unsupported texture dimension: " + name);
                    Textures.Add(new Texture { Name = name, Slot = slot, Dimension = unityDimension, Writable = kind == 4 });
                }
                else if (compute && (kind == 5 || kind == 6 || kind == 7 || kind == 8))
                    Resources.Add(new Resource { Name = name, Slot = slot, Writable = kind == 6 || kind == 8 });
                else throw new NotSupportedException("Unsupported shader resource: " + name);
            }
            foreach (Texture texture in Textures)
            {
                if (samplers.TryGetValue("sampler" + texture.Name, out int sampler) || samplers.TryGetValue(texture.Name + "Sampler", out sampler) ||
                    samplers.TryGetValue(texture.Name, out sampler))
                    texture.Sampler = sampler;
            }
            foreach (KeyValuePair<string, int> sampler in samplers)
                if (!Textures.Exists(texture => texture.Sampler == sampler.Value))
                    throw new NotSupportedException("Sampler " + sampler.Key + " must match its texture name or use sampler<TextureName> or <TextureName>Sampler.");
            for (int i = 0; i < Int(start); i++)
            {
                int record = start + Int(start + 4) + i * 24;
                string name = Name(start, record);
                if (!buffers.TryGetValue(name, out int slot)) continue;
                Buffer buffer = new() { Name = name, Slot = slot, Size = Int(record + 12) };
                for (int v = 0; v < Int(record + 4); v++)
                {
                    int variable = start + Int(record + 8) + v * (bytes[start + 17] >= 5 ? 40 : 24);
                    // Unused globals have no corresponding Unity property binding.
                    if ((Int(variable + 12) & 2) == 0) continue;
                    int type = start + Int(variable + 16);
                    int category = Short(type), scalar = Short(type + 2);
                    if (category > 3 || (category == 2) || (scalar != 3 && scalar != 2 && scalar != 19))
                        throw new NotSupportedException("Unsupported constant type for " + Name(start, variable) + ". Use float/int/uint scalars, vectors, or column-major matrices.");
                    if (category == 3 && Short(type + 6) != 4)
                        throw new NotSupportedException("Matrix constants must have four columns.");
                    buffer.Constants.Add(new Constant
                    {
                        Name = Name(start, variable), Offset = Int(variable + 4), ByteSize = Int(variable + 8), Type = scalar == 3 ? 0 : 1,
                        Rows = Short(type + 4), Columns = Short(type + 6), ArraySize = Short(type + 8), Matrix = category == 3
                    });
                }
                Buffers.Add(buffer);
            }
        }

        private void ReadThreadGroupSize(int start, int length)
        {
            int end = start + length;
            int position = start + 8;
            while (position < end)
            {
                uint token = BitConverter.ToUInt32(bytes, position);
                int opcode = (int)(token & 0x7ff);
                int words = (int)((token >> 24) & 0x7f);
                if (opcode == 0x35) words = Int(position + 4); // custom data uses an extended length
                if (words <= 0 || words > (end - position) / 4) throw new InvalidOperationException("Invalid compiled instruction length.");
                if (opcode == 0x9b && words == 4)
                {
                    for (int i = 0; i < 3; i++) ThreadGroupSize[i] = BitConverter.ToUInt32(bytes, position + 4 + i * 4);
                    return;
                }
                position += words * 4;
            }
        }

        private void ReadInputs(int start)
        {
            for (int i = 0; i < Int(start); i++)
            {
                int record = start + 8 + i * 24;
                if (Int(record + 8) != 0) continue;
                string semantic = Name(start, record).ToUpperInvariant();
                int index = Int(record + 4);
                int channel = semantic == "POSITION" && index == 0 ? 0 : semantic == "NORMAL" && index == 0 ? 1 :
                    semantic == "TANGENT" && index == 0 ? 2 : semantic == "COLOR" && index == 0 ? 3 :
                    semantic == "TEXCOORD" && index < 8 ? 4 + index : -1;
                if (channel < 0) throw new NotSupportedException("Unsupported vertex semantic: " + semantic + index);
                if (!Channels.Contains(channel)) Channels.Add(channel);
            }
        }

        internal void WriteCommon(AssetTypeValueField common, Dictionary<string, int> names)
        {
            foreach (Buffer buffer in Buffers)
            {
                AssetTypeValueField field = SerializedAssets.Append(common["m_ConstantBuffers"]);
                field["m_NameIndex"].AsInt = NameIndex(names, buffer.Name);
                field["m_Size"].AsInt = buffer.Size;
                field["m_IsPartialCB"].AsBool = true;
                foreach (Constant constant in buffer.Constants)
                {
                    AssetTypeValueField parameter = SerializedAssets.Append(field[constant.Matrix ? "m_MatrixParams" : "m_VectorParams"]);
                    parameter["m_NameIndex"].AsInt = NameIndex(names, constant.Name);
                    parameter["m_Index"].AsInt = constant.Offset;
                    parameter["m_ArraySize"].AsInt = constant.ArraySize;
                    parameter["m_Type"].AsSByte = (sbyte)constant.Type;
                    parameter[constant.Matrix ? "m_RowCount" : "m_Dim"].AsSByte = (sbyte)(constant.Matrix ? constant.Rows : constant.Columns);
                }
                AssetTypeValueField binding = SerializedAssets.Append(common["m_ConstantBufferBindings"]);
                binding["m_NameIndex"].AsInt = NameIndex(names, buffer.Name);
                binding["m_Index"].AsInt = buffer.Slot;
                binding["m_ArraySize"].AsInt = 1;
            }
            foreach (Texture texture in Textures)
            {
                AssetTypeValueField parameter = SerializedAssets.Append(common["m_TextureParams"]);
                parameter["m_NameIndex"].AsInt = NameIndex(names, texture.Name);
                parameter["m_Index"].AsInt = texture.Slot;
                parameter["m_SamplerIndex"].AsInt = texture.Sampler;
                parameter["m_Dim"].AsSByte = (sbyte)texture.Dimension;
            }
        }

        internal void Merge(DxbcReflection other)
        {
            foreach (Buffer incoming in other.Buffers)
            {
                Buffer existing = Buffers.Find(buffer => buffer.Name == incoming.Name);
                if (existing == null)
                {
                    if (Buffers.Exists(buffer => buffer.Slot == incoming.Slot))
                        throw new NotSupportedException("Different constant buffers cannot share a register across keyword variants: " + incoming.Name);
                    Buffers.Add(incoming);
                    continue;
                }
                if (existing.Slot != incoming.Slot || existing.Size != incoming.Size)
                    throw new NotSupportedException("Keep constant-buffer layouts identical across keyword variants: " + incoming.Name);
                foreach (Constant constant in incoming.Constants)
                {
                    Constant previous = existing.Constants.Find(item => item.Name == constant.Name);
                    if (previous == null)
                    {
                        foreach (Constant occupied in existing.Constants)
                            if ((long)constant.Offset < (long)occupied.Offset + occupied.ByteSize && (long)occupied.Offset < (long)constant.Offset + constant.ByteSize)
                                throw new NotSupportedException("Keep constant-buffer declarations identical across keyword variants: " + constant.Name + " overlaps " + occupied.Name);
                        existing.Constants.Add(constant);
                    }
                    else if (previous.Offset != constant.Offset || previous.Type != constant.Type || previous.Rows != constant.Rows ||
                        previous.Columns != constant.Columns || previous.ArraySize != constant.ArraySize || previous.Matrix != constant.Matrix || previous.ByteSize != constant.ByteSize)
                        throw new NotSupportedException("Keep constant types and offsets identical across keyword variants: " + constant.Name);
                }
            }
            foreach (Texture incoming in other.Textures)
            {
                Texture previous = Textures.Find(texture => texture.Name == incoming.Name);
                if (previous == null)
                {
                    if (Textures.Exists(texture => texture.Slot == incoming.Slot))
                        throw new NotSupportedException("Different textures cannot share a register across keyword variants: " + incoming.Name);
                    Textures.Add(incoming);
                }
                else if (previous.Slot != incoming.Slot || previous.Sampler != incoming.Sampler || previous.Dimension != incoming.Dimension)
                    throw new NotSupportedException("Keep resource registers identical across keyword variants: " + incoming.Name);
            }
        }

        private static int NameIndex(Dictionary<string, int> names, string name)
        {
            if (!names.TryGetValue(name, out int index)) { index = names.Count; names.Add(name, index); }
            return index;
        }

        internal void WriteParameters(AssetsFileWriter writer)
        {
            writer.Write(202012090); writer.Write(1 + Buffers.Count);
            for (int i = 0; i < 4; i++) writer.Write(0);
            foreach (Buffer buffer in Buffers)
            {
                BundleWriter.String(writer, buffer.Name);
                writer.Write(buffer.Size); writer.Write(0); writer.Write(0);
            }
            writer.Write(0);
        }

        internal void WriteD3DHeader(AssetsFileWriter writer)
        {
            int textures = 0, buffers = 0, samplers = 0;
            foreach (Texture texture in Textures)
            {
                textures = Math.Max(textures, texture.Slot + 1);
                samplers = Math.Max(samplers, texture.Sampler + 1);
            }
            foreach (Buffer buffer in Buffers) buffers = Math.Max(buffers, buffer.Slot + 1);
            writer.Write((byte)2); writer.Write((byte)textures); writer.Write((byte)buffers); writer.Write((byte)samplers);
            writer.Write((ushort)0); writer.Write(new byte[32]);
        }

        internal void WriteChannels(AssetsFileWriter writer)
        {
            int mask = 0;
            foreach (int channel in Channels) mask |= 1 << channel;
            writer.Write(mask); writer.Write(Channels.Count);
            foreach (int channel in Channels)
            {
                writer.Write(channel);
                writer.Write(channel == 0 ? 0 : channel == 1 ? 2 : channel == 2 ? 4 : channel == 3 ? 3 : channel + 1);
            }
        }
    }
}
