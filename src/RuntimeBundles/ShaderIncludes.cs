using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace RuntimeBundles
{
    internal sealed class ShaderIncludes : IDisposable
    {
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int OpenInclude(IntPtr self, int kind, IntPtr name, IntPtr parent, out IntPtr data, out uint length);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CloseInclude(IntPtr self, IntPtr data);

        private static readonly OpenInclude open = Open;
        private static readonly CloseInclude close = Close;
        private readonly ShaderLabOptions options;
        private readonly Dictionary<IntPtr, string> paths = new();
        private IntPtr table;
        private GCHandle handle;
        internal IntPtr Pointer { get; private set; }
        internal Exception Error { get; private set; }

        internal ShaderIncludes(ShaderLabOptions options)
        {
            this.options = options;
            try
            {
                table = Marshal.AllocHGlobal(IntPtr.Size * 2);
                Marshal.WriteIntPtr(table, Marshal.GetFunctionPointerForDelegate(open));
                Marshal.WriteIntPtr(table, IntPtr.Size, Marshal.GetFunctionPointerForDelegate(close));
                Pointer = Marshal.AllocHGlobal(IntPtr.Size * 2);
                handle = GCHandle.Alloc(this);
                Marshal.WriteIntPtr(Pointer, table);
                Marshal.WriteIntPtr(Pointer, IntPtr.Size, GCHandle.ToIntPtr(handle));
            }
            catch { Dispose(); throw; }
        }

#if !IL2CPP_INTEROP
        [AOT.MonoPInvokeCallback(typeof(OpenInclude))]
#endif
        private static int Open(IntPtr self, int kind, IntPtr name, IntPtr parent, out IntPtr data, out uint length)
        {
            ShaderIncludes context = (ShaderIncludes)GCHandle.FromIntPtr(Marshal.ReadIntPtr(self, IntPtr.Size)).Target;
            return context.Read(name, parent, out data, out length);
        }

        private int Read(IntPtr name, IntPtr parent, out IntPtr data, out uint length)
        {
            data = IntPtr.Zero;
            length = 0;
            try
            {
                if (paths.Count >= 128) throw new InvalidOperationException("Shader include nesting exceeds 128 files.");
                string requested = Marshal.PtrToStringAnsi(name).Replace('\\', '/');
                string parentPath = paths.TryGetValue(parent, out string includedPath) ? includedPath : options.SourcePath;
                string path = Resolve(requested, parentPath, out string source);
                byte[] bytes = Encoding.UTF8.GetBytes(source);
                IntPtr buffer = Marshal.AllocHGlobal(Math.Max(1, bytes.Length));
                try
                {
                    Marshal.Copy(bytes, 0, buffer, bytes.Length);
                    paths.Add(buffer, path);
                }
                catch { Marshal.FreeHGlobal(buffer); throw; }
                data = buffer;
                length = checked((uint)bytes.Length);
                return 0;
            }
            catch (Exception error)
            {
                Error = error;
                return unchecked((int)0x80004005);
            }
        }

        private string Resolve(string requested, string parent, out string source)
        {
            string directory = Path.GetDirectoryName(parent) ?? "";
            string relative = Path.Combine(directory, requested).Replace('\\', '/');
            if (TryVirtual(relative, out source)) return relative;
            if (TryVirtual(requested, out source)) return requested;
            if (File.Exists(relative)) { source = File.ReadAllText(relative); return Path.GetFullPath(relative); }
            foreach (string includeDirectory in options.IncludeDirectories)
            {
                string candidate = Path.Combine(includeDirectory, requested);
                if (TryVirtual(candidate.Replace('\\', '/'), out source)) return candidate;
                if (File.Exists(candidate)) { source = File.ReadAllText(candidate); return Path.GetFullPath(candidate); }
            }
            throw new FileNotFoundException("Shader include '" + requested + "' referenced by '" + parent +
                "' was not found. Supply it through ShaderLabOptions.Includes or IncludeDirectories.", requested);
        }

        private bool TryVirtual(string path, out string source)
        {
            string normalized = Normalize(path);
            foreach (KeyValuePair<string, string> item in options.Includes)
            {
                if (!string.Equals(Normalize(item.Key), normalized, StringComparison.OrdinalIgnoreCase)) continue;
                source = item.Value ?? throw new ArgumentException("Shader include text cannot be null: " + item.Key);
                return true;
            }
            source = null;
            return false;
        }

        private static string Normalize(string path)
        { return Path.GetFullPath(path.Replace('\\', '/')).Replace('\\', '/'); }

#if !IL2CPP_INTEROP
        [AOT.MonoPInvokeCallback(typeof(CloseInclude))]
#endif
        private static int Close(IntPtr self, IntPtr data)
        {
            ShaderIncludes context = (ShaderIncludes)GCHandle.FromIntPtr(Marshal.ReadIntPtr(self, IntPtr.Size)).Target;
            if (context.paths.Remove(data)) Marshal.FreeHGlobal(data);
            return 0;
        }

        public void Dispose()
        {
            foreach (IntPtr buffer in paths.Keys) Marshal.FreeHGlobal(buffer);
            paths.Clear();
            if (handle.IsAllocated) handle.Free();
            if (Pointer != IntPtr.Zero) { Marshal.FreeHGlobal(Pointer); Pointer = IntPtr.Zero; }
            if (table != IntPtr.Zero) { Marshal.FreeHGlobal(table); table = IntPtr.Zero; }
            GC.KeepAlive(open);
            GC.KeepAlive(close);
        }
    }
}
