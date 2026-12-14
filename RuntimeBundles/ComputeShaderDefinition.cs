using System;

namespace RuntimeBundles
{
    public sealed class ComputeShaderDefinition
    {
        public string Source { get; set; } = "";
        public string[] Kernels { get; set; } = new[] { "CSMain" };
        public string[] Keywords { get; set; } = Array.Empty<string>();

        internal ComputeShaderDefinition Snapshot()
        {
            if (Kernels == null || Keywords == null) throw new ArgumentException("Kernel and keyword arrays are required.");
            return new ComputeShaderDefinition { Source = Source, Kernels = (string[])Kernels.Clone(), Keywords = (string[])Keywords.Clone() };
        }
    }
}
