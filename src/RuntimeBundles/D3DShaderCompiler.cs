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
            return Compile(source, entryPoint, vertex ? "vs_4_0" : "ps_4_0");
        }

        internal static byte[] Compile(string source, string entryPoint, string target)
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) throw new PlatformNotSupportedException("The HLSL compiler currently targets Windows D3D11.");
            if (string.IsNullOrWhiteSpace(source)) throw new ArgumentException("HLSL source is required.", nameof(source));
            if (string.IsNullOrWhiteSpace(entryPoint)) throw new ArgumentException("An entry point is required.", nameof(entryPoint));
            byte[] text = Encoding.UTF8.GetBytes(source);
            IntPtr code = IntPtr.Zero, diagnostics = IntPtr.Zero;
            try
            {
                int result = D3DCompile(text, (UIntPtr)text.Length, "runtime.hlsl", IntPtr.Zero, IntPtr.Zero,
                    entryPoint, target, (1u << 11) | (1u << 15), 0, out code, out diagnostics);
                if (result < 0) throw new ShaderCompilationException(entryPoint, target,
                    diagnostics == IntPtr.Zero ? "HRESULT 0x" + result.ToString("X8") : Encoding.UTF8.GetString(ReadBlob(diagnostics)).TrimEnd('\0'));
                byte[] bytecode = ReadBlob(code);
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

    }
}
