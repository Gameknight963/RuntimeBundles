using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

// Research probe for exact player binaries. These offsets are not a supported runtime API.
public static class NativeShaderIdentityProbe
{
    private sealed class NativeProfile
    {
        public string playerHash;
        public int managerRva;
        public int lookupRva;
        public int pathsOffset;
    }

    private static NativeProfile Profile(string version)
    {
        switch (version)
        {
            case "2021.3.35f1": return new NativeProfile
            {
                playerHash = "931018C362B34DDFCD5BFA8BCD873F036BF7475D9AE08453AEEA6B4D4AF3EFBB",
                managerRva = 0x1b41268, lookupRva = 0x6924d0, pathsOffset = 0x1d8
            };
            case "2022.3.62f3": return new NativeProfile
            {
                playerHash = "DC005461655B67912029EEA6BCC303FE244C3A336E2046107F934B901AB9CE2B",
                managerRva = 0x1d34f10, lookupRva = 0x7fe400, pathsOffset = 0x208
            };
            default: throw new InvalidOperationException("No examined native profile for Unity " + version);
        }
    }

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
            NativeProfile profile = Profile(Application.unityVersion);
            ProcessModule module = FindPlayer();
            using FileStream input = File.OpenRead(module.FileName);
            using SHA256 hash = SHA256.Create();
            Require(BitConverter.ToString(hash.ComputeHash(input)).Replace("-", "") == profile.playerHash, "UnityPlayer.dll differs from the examined binary; refusing native calls.");

            IntPtr manager = Marshal.ReadIntPtr(IntPtr.Add(module.BaseAddress, profile.managerRva));
            Require(manager != IntPtr.Zero, "PersistentManager is unavailable.");
            IntPtr remapper = Marshal.ReadIntPtr(manager, 0x58);
            // Remapper::InstanceIDToSerializedObjectIdentifier works without a serialization context.
            // InstanceIDToLocalSerializedObjectIdentifier assumes an active context and crashes without one.
            GlobalLookup global = Marshal.GetDelegateForFunctionPointer<GlobalLookup>(IntPtr.Add(module.BaseAddress, profile.lookupRva));
            IntPtr paths = Marshal.ReadIntPtr(manager, profile.pathsOffset);
            Evidence evidence = new() { unityVersion = Application.unityVersion };
            evidence.identities.Add(Lookup("bundle-target", bundled, paths, remapper, global));
            evidence.identities.Add(Lookup("find-target", found, paths, remapper, global));
            evidence.identities.Add(Lookup("find-standard", standard, paths, remapper, global));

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
            try { Require(!global(remapper, transient.GetInstanceID(), out Identifier ignored), "Transient object unexpectedly has a persistent identity."); }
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
