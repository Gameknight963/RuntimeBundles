using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace RuntimeBundles
{
    public sealed class ShaderDefinition
    {
        public ShaderPass[] Passes { get; set; } = Array.Empty<ShaderPass>();
        public ShaderProperty[] Properties { get; set; } = Array.Empty<ShaderProperty>();
        public string[] Keywords { get; set; } = Array.Empty<string>();
        public int RenderQueue { get; set; } = -1;

        internal ShaderDefinition Snapshot()
        {
            if (Passes == null || Properties == null || Keywords == null) throw new ArgumentException("Pass, property, and keyword arrays are required.");
            ShaderPass[] passes = new ShaderPass[Passes.Length];
            ShaderProperty[] properties = new ShaderProperty[Properties.Length];
            for (int i = 0; i < passes.Length; i++) passes[i] = Passes[i]?.Snapshot();
            for (int i = 0; i < properties.Length; i++) properties[i] = Properties[i]?.Snapshot();
            return new ShaderDefinition { Passes = passes, Properties = properties, Keywords = (string[])Keywords.Clone(), RenderQueue = RenderQueue };
        }
    }

    public sealed class ShaderPass
    {
        public string Source { get; set; } = "";
        public string Name { get; set; } = "";
        public string VertexEntry { get; set; } = "Vert";
        public string FragmentEntry { get; set; } = "Frag";
        public CullMode Cull { get; set; } = CullMode.Off;
        public bool DepthWrite { get; set; }
        public CompareFunction DepthTest { get; set; } = CompareFunction.Always;
        public BlendMode SourceBlend { get; set; } = BlendMode.One;
        public BlendMode DestinationBlend { get; set; } = BlendMode.Zero;
        public BlendMode SourceAlphaBlend { get; set; } = BlendMode.One;
        public BlendMode DestinationAlphaBlend { get; set; } = BlendMode.Zero;
        public BlendOp BlendOperation { get; set; } = BlendOp.Add;
        public ColorWriteMask ColorMask { get; set; } = ColorWriteMask.All;

        internal ShaderPass Snapshot() { return (ShaderPass)MemberwiseClone(); }
    }

    public enum ShaderPropertyKind { Color = 0, Vector = 1, Float = 2, Texture = 4, Integer = 5 }

    public sealed class ShaderProperty
    {
        public string Name { get; set; } = "";
        public ShaderPropertyKind Kind { get; set; } = ShaderPropertyKind.Float;
        public Vector4 DefaultValue { get; set; }
        public int DefaultInteger { get; set; }
        public TextureDimension TextureDimension { get; set; } = TextureDimension.Tex2D;
        public string DefaultTexture { get; set; } = "white";

        internal ShaderProperty Snapshot() { return (ShaderProperty)MemberwiseClone(); }
    }
}
