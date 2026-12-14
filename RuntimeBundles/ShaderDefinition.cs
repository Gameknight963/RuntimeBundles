using System;
using System.Collections.Generic;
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
        public Dictionary<string, string> Tags { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public int Lod { get; set; }
        public string Fallback { get; set; }

        internal ShaderDefinition Snapshot()
        {
            if (Passes == null || Properties == null || Keywords == null || Tags == null) throw new ArgumentException("Passes, properties, keywords, and tags are required.");
            ShaderPass[] passes = new ShaderPass[Passes.Length];
            ShaderProperty[] properties = new ShaderProperty[Properties.Length];
            for (int i = 0; i < passes.Length; i++) passes[i] = Passes[i]?.Snapshot();
            for (int i = 0; i < properties.Length; i++) properties[i] = Properties[i]?.Snapshot();
            return new ShaderDefinition { Passes = passes, Properties = properties, Keywords = (string[])Keywords.Clone(), RenderQueue = RenderQueue,
                Tags = new Dictionary<string, string>(Tags, StringComparer.OrdinalIgnoreCase), Lod = Lod, Fallback = Fallback };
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
        public BlendOp? AlphaBlendOperation { get; set; }
        public bool DepthClip { get; set; } = true;
        public bool AlphaToMask { get; set; }
        public float OffsetFactor { get; set; }
        public float OffsetUnits { get; set; }
        public Dictionary<string, string> Tags { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public ShaderStencil Stencil { get; set; } = new();
        internal ShaderSourceContext Context { get; set; }
        internal int[] VariantMasks { get; set; }

        internal ShaderPass Snapshot()
        {
            ShaderPass copy = (ShaderPass)MemberwiseClone();
            copy.Tags = Tags == null ? null : new Dictionary<string, string>(Tags, StringComparer.OrdinalIgnoreCase);
            copy.Stencil = Stencil?.Snapshot();
            copy.Context = Context?.Snapshot();
            copy.VariantMasks = VariantMasks == null ? null : (int[])VariantMasks.Clone();
            return copy;
        }
    }

    public sealed class ShaderStencil
    {
        public byte Reference { get; set; }
        public byte ReadMask { get; set; } = 255;
        public byte WriteMask { get; set; } = 255;
        public CompareFunction FrontComparison { get; set; } = CompareFunction.Always;
        public CompareFunction BackComparison { get; set; } = CompareFunction.Always;
        public StencilOp FrontPass { get; set; }
        public StencilOp FrontFail { get; set; }
        public StencilOp FrontDepthFail { get; set; }
        public StencilOp BackPass { get; set; }
        public StencilOp BackFail { get; set; }
        public StencilOp BackDepthFail { get; set; }
        internal ShaderStencil Snapshot() { return (ShaderStencil)MemberwiseClone(); }
    }

    public enum ShaderPropertyKind { Color = 0, Vector = 1, Float = 2, Range = 3, Texture = 4, Integer = 5 }

    public sealed class ShaderProperty
    {
        public string Name { get; set; } = "";
        public string Description { get; set; }
        public string[] Attributes { get; set; } = Array.Empty<string>();
        public ShaderPropertyFlags Flags { get; set; }
        public ShaderPropertyKind Kind { get; set; } = ShaderPropertyKind.Float;
        public Vector4 DefaultValue { get; set; }
        public int DefaultInteger { get; set; }
        public TextureDimension TextureDimension { get; set; } = TextureDimension.Tex2D;
        public string DefaultTexture { get; set; } = "white";

        internal ShaderProperty Snapshot()
        {
            ShaderProperty copy = (ShaderProperty)MemberwiseClone();
            copy.Attributes = Attributes == null ? null : (string[])Attributes.Clone();
            return copy;
        }
    }
}
