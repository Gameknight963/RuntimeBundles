using System;
using System.Collections.Generic;

namespace RuntimeBundles
{
    public sealed class ShaderLabOptions
    {
        public string SourcePath { get; set; } = "runtime.shader";
        public int SubShaderIndex { get; set; }
        public string[] IncludeDirectories { get; set; } = Array.Empty<string>();
        public Dictionary<string, string> Includes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Defines { get; set; } = new(StringComparer.Ordinal);

        internal ShaderLabOptions Snapshot()
        {
            if (string.IsNullOrWhiteSpace(SourcePath) || IncludeDirectories == null || Includes == null || Defines == null)
                throw new ArgumentException("SourcePath, include directories, includes, and defines are required.");
            return new ShaderLabOptions
            {
                SourcePath = SourcePath, SubShaderIndex = SubShaderIndex,
                IncludeDirectories = (string[])IncludeDirectories.Clone(),
                Includes = new Dictionary<string, string>(Includes, StringComparer.OrdinalIgnoreCase),
                Defines = new Dictionary<string, string>(Defines, StringComparer.Ordinal)
            };
        }
    }

    public sealed class ShaderLabShader
    {
        public string Name { get; }
        public ShaderDefinition Definition { get; }
        internal ShaderLabShader(string name, ShaderDefinition definition) { Name = name; Definition = definition; }
    }

    internal sealed class ShaderSourceContext
    {
        internal ShaderLabOptions Options;
        internal int Target = 25;
        internal ShaderSourceContext Snapshot() { return new ShaderSourceContext { Options = Options.Snapshot(), Target = Target }; }
    }
}
