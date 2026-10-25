using System;
using System.Runtime.InteropServices;
using System.Text;

namespace RuntimeBundles
{
    public sealed class ShaderCompilationException : Exception
    {
        public string EntryPoint { get; }
        public string Target { get; }

        internal ShaderCompilationException(string entryPoint, string target, string diagnostics)
            : base("HLSL compilation failed for " + entryPoint + " (" + target + "): " + diagnostics)
        { EntryPoint = entryPoint; Target = target; }
    }

    internal static class D3DShaderCompiler
    {
        [DllImport("d3dcompiler_47.dll", CallingConvention = CallingConvention.StdCall, CharSet = CharSet.Ansi)]
        private static extern int D3DCompile(byte[] source, UIntPtr sourceLength, string sourceName,
            IntPtr defines, IntPtr include, string entryPoint, string target, uint flags, uint effectFlags,
            out IntPtr code, out IntPtr diagnostics);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate IntPtr GetBufferPointer(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate UIntPtr GetBufferSize(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint ReleaseBlob(IntPtr self);

        internal static byte[] Compile(string source, string entryPoint, bool vertex)
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) throw new PlatformNotSupportedException("The HLSL compiler currently targets Windows D3D11.");
            if (string.IsNullOrWhiteSpace(source)) throw new ArgumentException("HLSL source is required.", nameof(source));
            if (string.IsNullOrWhiteSpace(entryPoint)) throw new ArgumentException("An entry point is required.", nameof(entryPoint));
            string target = vertex ? "vs_4_0" : "ps_4_0";
            byte[] text = Encoding.UTF8.GetBytes(source);
            IntPtr code = IntPtr.Zero, diagnostics = IntPtr.Zero;
            try
            {
                int result = D3DCompile(text, (UIntPtr)text.Length, "runtime.hlsl", IntPtr.Zero, IntPtr.Zero,
                    entryPoint, target, (1u << 11) | (1u << 15), 0, out code, out diagnostics);
                if (result < 0) throw new ShaderCompilationException(entryPoint, target,
                    diagnostics == IntPtr.Zero ? "HRESULT 0x" + result.ToString("X8") : Encoding.UTF8.GetString(ReadBlob(diagnostics)).TrimEnd('\0'));
                byte[] bytecode = ReadBlob(code);
                ValidateBindings(bytecode, vertex);
                return bytecode;
            }
            finally { Release(code); Release(diagnostics); }
        }

        private static byte[] ReadBlob(IntPtr blob)
        {
            IntPtr table = Marshal.ReadIntPtr(blob);
            GetBufferPointer pointer = Marshal.GetDelegateForFunctionPointer<GetBufferPointer>(Marshal.ReadIntPtr(table, 3 * IntPtr.Size));
            GetBufferSize size = Marshal.GetDelegateForFunctionPointer<GetBufferSize>(Marshal.ReadIntPtr(table, 4 * IntPtr.Size));
            byte[] bytes = new byte[checked((int)size(blob).ToUInt64())];
            Marshal.Copy(pointer(blob), bytes, 0, bytes.Length);
            return bytes;
        }

        private static void Release(IntPtr blob)
        {
            if (blob == IntPtr.Zero) return;
            ReleaseBlob release = Marshal.GetDelegateForFunctionPointer<ReleaseBlob>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(blob), 2 * IntPtr.Size));
            release(blob);
        }

        private static void ValidateBindings(byte[] bytecode, bool vertex)
        {
            int chunks = checked((int)BitConverter.ToUInt32(bytecode, 28));
            bool vertexInput = false;
            for (int i = 0; i < chunks; i++)
            {
                int start = checked((int)BitConverter.ToUInt32(bytecode, 32 + i * 4));
                string kind = Encoding.ASCII.GetString(bytecode, start, 4);
                int data = start + 8;
                if (kind == "RDEF" && (BitConverter.ToUInt32(bytecode, data) != 0 || BitConverter.ToUInt32(bytecode, data + 8) != 0))
                    throw new NotSupportedException("This Shader profile does not yet support constant buffers, textures, or other bound resources.");
                if (!vertex || kind != "ISGN") continue;
                int count = checked((int)BitConverter.ToUInt32(bytecode, data));
                if (count != 1) throw new NotSupportedException("The vertex entry must accept only POSITION0.");
                int parameter = data + 8;
                int nameOffset = checked((int)BitConverter.ToUInt32(bytecode, parameter));
                int nameStart = data + nameOffset;
                int nameEnd = Array.IndexOf(bytecode, (byte)0, nameStart);
                string semantic = Encoding.ASCII.GetString(bytecode, nameStart, nameEnd - nameStart);
                vertexInput = semantic.Equals("POSITION", StringComparison.OrdinalIgnoreCase) &&
                    BitConverter.ToUInt32(bytecode, parameter + 4) == 0 && BitConverter.ToUInt32(bytecode, parameter + 8) == 0 &&
                    BitConverter.ToUInt32(bytecode, parameter + 12) == 3 && BitConverter.ToUInt32(bytecode, parameter + 16) == 0;
            }
            if (vertex && !vertexInput) throw new NotSupportedException("The vertex entry must accept a floating-point POSITION0 input in register 0.");
        }
    }
}
