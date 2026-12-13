using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;

// Research probe for a native lookup discovered from loaded instructions.
public static class NativeShaderIdentityProbe
{
    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct Identifier
    {
        [FieldOffset(0)] public int file;
        [FieldOffset(8)] public long path;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    private delegate bool GlobalLookup(IntPtr remapper, int instanceId, out Identifier result);

    [Serializable]
    public sealed class Identity
    {
        public string label;
        public string shaderName;
        public int instanceId;
        public int globalFileIndex;
        public long pathId;
        public string filePath;
    }

    [Serializable]
    private sealed class Evidence
    {
        public string unityVersion;
        public string resolver;
        public List<Identity> identities = new();
    }

    [Serializable] private sealed class Metadata { public ShaderMetadata[] shaders = null; }
    [Serializable] private sealed class ShaderMetadata { public long pathId = 0; }

    public static void Run(BundleVerification.RunResult results, Shader bundled, Shader found, Shader standard)
    {
        BundleVerification.CaseResult test = new() { name = "native-shader-identity" };
        results.cases.Add(test);
        try
        {
            Require(IntPtr.Size == 8 && Application.platform == RuntimePlatform.WindowsPlayer, "Probe requires an examined Windows x64 player.");
            ProcessModule module = FindPlayer();
            NativeIdentityDiscovery.Resolution resolved = NativeIdentityDiscovery.Resolve(module);
            // Remapper::InstanceIDToSerializedObjectIdentifier works without a serialization context.
            // InstanceIDToLocalSerializedObjectIdentifier assumes an active context and crashes without one.
            GlobalLookup global = Marshal.GetDelegateForFunctionPointer<GlobalLookup>(resolved.lookup);
            Evidence evidence = new() { unityVersion = Application.unityVersion, resolver = "instruction-patterns" };
            evidence.identities.Add(Lookup("bundle-target", bundled, resolved.paths, resolved.remapper, global));
            evidence.identities.Add(Lookup("find-target", found, resolved.paths, resolved.remapper, global));
            evidence.identities.Add(Lookup("find-standard", standard, resolved.paths, resolved.remapper, global));

            // The fixture is only an independent oracle. Lookup itself receives an Object, not a file.
            string root = Path.GetDirectoryName(Application.dataPath);
            Metadata expected = JsonUtility.FromJson<Metadata>(File.ReadAllText(Path.Combine(root, "fallback-probes", "fallback-target.metadata.json")));
            Require(evidence.identities[0].pathId == expected.shaders[0].pathId, "Native path ID differs from the independently parsed bundle object ID.");
            Require(evidence.identities[0].filePath.StartsWith("archive:/CAB-", StringComparison.Ordinal), "Bundle object did not resolve to an archive path.");
            Require(bundled.GetInstanceID() != found.GetInstanceID(), "Expected distinct bundle and scene objects.");
            string previousPath = Path.Combine(root, "fallback-probes", "native-identities-used.json");
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "--native-links") >= 0)
            {
                Evidence previous = JsonUtility.FromJson<Evidence>(File.ReadAllText(previousPath));
                Require(previous.identities.Count == evidence.identities.Count, "Generated bundle identity count differs.");
                for (int i = 0; i < evidence.identities.Count; i++)
                    Require(previous.identities[i].pathId == evidence.identities[i].pathId &&
                        previous.identities[i].filePath == evidence.identities[i].filePath,
                        "Generated bundle uses a different persistent identity: " + evidence.identities[i].label);
            }

            Material transient = new(bundled);
            try { Require(!global(resolved.remapper, transient.GetInstanceID(), out Identifier ignored), "Transient object unexpectedly has a persistent identity."); }
            finally { UnityEngine.Object.DestroyImmediate(transient); }

            string json = JsonUtility.ToJson(evidence, true);
            File.WriteAllText(Path.Combine(root, "native-shader-identities.json"), json);
            test.observation = json;
            test.passed = true;
        }
        catch (Exception error) { test.error = error.ToString(); UnityEngine.Debug.LogException(error); }
    }

    private static Identity Lookup(string label, Shader shader, IntPtr paths, IntPtr remapper, GlobalLookup global)
    {
        Require(shader != null, "Shader is unavailable: " + label);
        int instanceId = shader.GetInstanceID();
        Require(global(remapper, instanceId, out Identifier identifier), "Object has no persistent identity: " + label);
        Require(identifier.file >= 0 && identifier.file < 4096, "Unexpected persistent file index.");

        // PathIDToPathNameInternal indexes a table of 40-byte core::string values.
        // Read the existing string instead of constructing an owning C++ string across the interop boundary.
        IntPtr text = IntPtr.Add(paths, checked(identifier.file * 40));
        bool small = Marshal.ReadByte(text, 0x20) == 1;
        long length = small ? 24 - (sbyte)Marshal.ReadByte(text, 0x18) : Marshal.ReadInt64(text, 0x10);
        Require(length > 0 && length < 1024, "Unexpected persistent filename length.");
        byte[] bytes = new byte[(int)length];
        Marshal.Copy(small ? text : Marshal.ReadIntPtr(text), bytes, 0, bytes.Length);
        return new Identity
        {
            label = label, shaderName = shader.name, instanceId = instanceId,
            globalFileIndex = identifier.file,
            pathId = identifier.path, filePath = Encoding.UTF8.GetString(bytes)
        };
    }

    private static ProcessModule FindPlayer()
    {
        using Process process = Process.GetCurrentProcess();
        foreach (ProcessModule module in process.Modules)
            if (string.Equals(module.ModuleName, "UnityPlayer.dll", StringComparison.OrdinalIgnoreCase)) return module;
        throw new InvalidOperationException("UnityPlayer.dll is not loaded.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
