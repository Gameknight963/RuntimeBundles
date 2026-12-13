using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

public static class NativeIdentityDiscovery
{
    public sealed class Resolution
    {
        public IntPtr manager;
        public IntPtr remapper;
        public IntPtr paths;
        public IntPtr lookup;
    }

    private sealed class Section
    {
        public int rva;
        public int size;
        public byte[] bytes;
    }

    public static Resolution Resolve(ProcessModule module)
    {
        Section code = ReadSection(module.BaseAddress, ".text", true);
        Section data = ReadSection(module.BaseAddress, ".data", false);
        // GetPathName's prologue, with the lock displacement left unspecified.
        int[] prologue = Pattern("48 89 5C 24 08 48 89 74 24 10 48 89 7C 24 18 41 56 48 83 EC 30 4C 8B F1 41 8B D8 48 81 C1 ?? ?? ?? ?? 48 8B FA");
        List<int> matches = Find(code.bytes, prologue, 0, code.bytes.Length);
        Require(matches.Count == 1, "Expected one GetPathName instruction pattern, found " + matches.Count);
        int entry = matches[0];
        int remapperLoad = Unique(code.bytes, Pattern("49 8B 4E ?? 4C 8D 44 24 ??"), entry, entry + 128);
        int remapperOffset = code.bytes[remapperLoad + 3];
        int lookupCall = Unique(code.bytes, Pattern("E8 ?? ?? ?? ??"), remapperLoad, remapperLoad + 40);
        int lookupRva = code.rva + lookupCall + 5 + BitConverter.ToInt32(code.bytes, lookupCall + 1);
        int lookupOffset = lookupRva - code.rva;
        Require(Match(code.bytes, lookupOffset, Pattern("89 54 24 10 57 48 83 EC 20 8B 81")), "Unrecognized identity lookup body.");
        int virtualCall = Unique(code.bytes, Pattern("FF 50 ??"), entry, entry + 192);
        int virtualSlot = code.bytes[virtualCall + 2];

        HashSet<int> globals = new();
        int entryRva = code.rva + entry;
        for (int i = 35; i < code.bytes.Length - 5; i++)
        {
            if (code.bytes[i] != 0xe8 || code.rva + i + 5 + BitConverter.ToInt32(code.bytes, i + 1) != entryRva) continue;
            for (int j = i - 35; j < i; j++)
            {
                // Call sites either load the manager directly or call its one-instruction getter.
                if (Match(code.bytes, j, Pattern("48 8B 0D ?? ?? ?? ??")))
                    AddGlobal(globals, code.rva + j + 7 + BitConverter.ToInt32(code.bytes, j + 3), data);
                if (code.bytes[j] != 0xe8 || j + 5 > i) continue;
                int getter = j + 5 + BitConverter.ToInt32(code.bytes, j + 1);
                if (Match(code.bytes, getter, Pattern("48 8B 05 ?? ?? ?? ?? C3")))
                    AddGlobal(globals, code.rva + getter + 7 + BitConverter.ToInt32(code.bytes, getter + 3), data);
            }
        }
        Require(globals.Count == 1, "Expected one manager global from GetPathName callers, found " + globals.Count);
        int managerRva = 0;
        foreach (int candidate in globals) managerRva = candidate;
        IntPtr manager = Marshal.ReadIntPtr(IntPtr.Add(module.BaseAddress, managerRva));
        Require(manager != IntPtr.Zero, "Discovered manager is null.");
        IntPtr vtable = Marshal.ReadIntPtr(manager);
        long methodOffset = Marshal.ReadIntPtr(vtable, virtualSlot).ToInt64() - module.BaseAddress.ToInt64() - code.rva;
        Require(methodOffset >= 0 && methodOffset < code.bytes.Length - 96, "Filename method is outside executable code.");
        int pathsLoad = Unique(code.bytes, Pattern("48 8B 81 ?? ?? ?? ??"), (int)methodOffset, (int)methodOffset + 96);
        int pathsOffset = BitConverter.ToInt32(code.bytes, pathsLoad + 3);
        Require(pathsOffset > 0 && pathsOffset < 4096, "Unexpected filename-table displacement.");
        return new Resolution
        {
            manager = manager, remapper = Marshal.ReadIntPtr(manager, remapperOffset),
            paths = Marshal.ReadIntPtr(manager, pathsOffset), lookup = IntPtr.Add(module.BaseAddress, lookupRva)
        };
    }

    private static void AddGlobal(HashSet<int> values, int rva, Section data)
    {
        if (rva >= data.rva && rva <= data.rva + data.size - IntPtr.Size) values.Add(rva);
    }

    private static Section ReadSection(IntPtr module, string name, bool copy)
    {
        int pe = Marshal.ReadInt32(module, 0x3c);
        Require(Marshal.ReadInt32(module, pe) == 0x4550, "Invalid PE header.");
        int count = (ushort)Marshal.ReadInt16(module, pe + 6);
        int table = pe + 24 + (ushort)Marshal.ReadInt16(module, pe + 20);
        for (int i = 0; i < count; i++)
        {
            IntPtr header = IntPtr.Add(module, table + i * 40);
            if (Marshal.PtrToStringAnsi(header, 8).TrimEnd('\0') != name) continue;
            Section result = new() { rva = Marshal.ReadInt32(header, 12), size = Marshal.ReadInt32(header, 8) };
            if (copy)
            {
                result.bytes = new byte[result.size];
                Marshal.Copy(IntPtr.Add(module, result.rva), result.bytes, 0, result.size);
            }
            return result;
        }
        throw new InvalidOperationException("Missing PE section " + name);
    }

    private static int Unique(byte[] bytes, int[] pattern, int start, int end)
    {
        List<int> matches = Find(bytes, pattern, start, Math.Min(end, bytes.Length));
        Require(matches.Count == 1, "Expected one instruction match, found " + matches.Count);
        return matches[0];
    }

    private static List<int> Find(byte[] bytes, int[] pattern, int start, int end)
    {
        List<int> matches = new();
        for (int i = start; i <= end - pattern.Length; i++)
            if (Match(bytes, i, pattern)) matches.Add(i);
        return matches;
    }

    private static bool Match(byte[] bytes, int start, int[] pattern)
    {
        if (start < 0 || start > bytes.Length - pattern.Length) return false;
        for (int i = 0; i < pattern.Length; i++)
            if (pattern[i] >= 0 && bytes[start + i] != pattern[i]) return false;
        return true;
    }

    private static int[] Pattern(string text)
    {
        string[] tokens = text.Split(' ');
        int[] result = new int[tokens.Length];
        for (int i = 0; i < tokens.Length; i++) result[i] = tokens[i] == "??" ? -1 : Convert.ToInt32(tokens[i], 16);
        return result;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
