using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityShaderParser.Common;
using SL = UnityShaderParser.ShaderLab;

namespace RuntimeBundles
{
    public static class ShaderLab
    {
        public static ShaderLabShader Parse(string source, ShaderLabOptions options = null)
        {
            if (string.IsNullOrWhiteSpace(source)) throw new ArgumentException("ShaderLab source is required.", nameof(source));
            ShaderLabOptions settings = (options ?? new ShaderLabOptions()).Snapshot();
            settings.SourcePath = Path.GetFullPath(settings.SourcePath);
            SL.ShaderLabParserConfig config = new()
            {
                ParseEmbeddedHLSL = false, IncludeProgramBlockPreamble = false,
                BasePath = Path.GetDirectoryName(settings.SourcePath), FileName = Path.GetFileName(settings.SourcePath),
                DiagnosticFilter = DiagnosticFlags.OnlyErrors
            };
            List<Token<SL.TokenKind>> tokens = SL.ShaderLabLexer.Lex(source, config.BasePath, config.FileName, false, out List<Diagnostic> lexerDiagnostics);
            SL.ShaderNode shader = SL.ShaderLabParser.ParseShader(tokens, config, out List<Diagnostic> diagnostics);
            diagnostics.InsertRange(0, lexerDiagnostics);
            if (diagnostics.Count != 0) throw new FormatException(string.Join(Environment.NewLine, diagnostics));
            if (tokens.Any(token => token.Kind != SL.TokenKind.EndOfFileToken && token.Span.StartIndex >= shader.Span.EndIndex))
                throw new FormatException(settings.SourcePath + ": Unexpected content after the Shader block.");
            if (settings.SubShaderIndex < 0 || settings.SubShaderIndex >= shader.SubShaders.Count)
                throw new ArgumentOutOfRangeException(nameof(options), "SubShaderIndex does not select an existing SubShader.");
            if (!string.IsNullOrEmpty(shader.Fallback)) throw Unsupported(shader, "Fallback dependencies; remove Fallback or use Fallback Off");
            if (shader.Dependencies.Count != 0) throw Unsupported(shader, "Shader dependencies");
            SL.SubShaderNode subshader = shader.SubShaders[settings.SubShaderIndex];
            if (subshader.ProgramBlocks.Count != 0) throw Unsupported(subshader, "Surface Shader generation; supply explicit vertex/fragment Pass blocks");
            if (subshader.Passes.Count == 0) throw Unsupported(subshader, "SubShaders without explicit programmable passes");
            ShaderDefinition definition = new() { Properties = shader.Properties.Select(ConvertProperty).ToArray() };
            ShaderPass inherited = NewPass();
            ApplyCommands(subshader.Commands, inherited, definition);
            List<string> keywords = new();
            List<string[][]> groups = new();
            List<ShaderPass> passes = new();
            foreach (SL.ShaderPassNode node in subshader.Passes)
            {
                if (!(node is SL.ShaderCodePassNode code)) throw Unsupported(node, "GrabPass and UsePass; supply an explicit vertex/fragment Pass");
                if (code.ProgramBlocks.Count != 1) throw Unsupported(code, "Passes without exactly one HLSLPROGRAM or CGPROGRAM block");
                if (code.ProgramBlocks[0].Kind == SL.ProgramKind.Glsl) throw Unsupported(code, "GLSLPROGRAM");
                ShaderPass pass = inherited.Snapshot();
                pass.Tags.Clear();
                ApplyCommands(code.Commands, pass, null);
                pass.Context = new ShaderSourceContext { Options = settings };
                string program = code.ProgramBlocks[0].FullCode;
                if (code.ProgramBlocks[0].Kind == SL.ProgramKind.Cg)
                    program = "#include \"HLSLSupport.cginc\"\n#include \"UnityShaderVariables.cginc\"\n" + program;
                groups.Add(ShaderLabPrograms.Configure(program, pass, keywords, node));
                passes.Add(pass);
            }
            if (keywords.Count > 8) throw new NotSupportedException("ShaderLab currently supports up to eight keyword names across the selected SubShader.");
            for (int i = 0; i < passes.Count; i++) passes[i].VariantMasks = ShaderLabPrograms.Variants(groups[i], keywords);
            definition.Keywords = keywords.ToArray();
            definition.Passes = passes.ToArray();
            return new ShaderLabShader(shader.Name, definition);
        }

        public static ShaderLabShader ParseFile(string path, ShaderLabOptions options = null)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A shader file path is required.", nameof(path));
            ShaderLabOptions settings = (options ?? new ShaderLabOptions()).Snapshot();
            settings.SourcePath = Path.GetFullPath(path);
            return Parse(File.ReadAllText(settings.SourcePath), settings);
        }

        private static ShaderPass NewPass()
        { return new ShaderPass { Cull = UnityEngine.Rendering.CullMode.Back, DepthWrite = true, DepthTest = CompareFunction.LessEqual }; }

        private static ShaderProperty ConvertProperty(SL.ShaderPropertyNode node)
        {
            ShaderProperty property = new() { Name = node.Uniform, Description = node.Name, Attributes = node.Attributes.ToArray() };
            switch (node.Kind)
            {
                case SL.ShaderPropertyKind.Float:
                case SL.ShaderPropertyKind.Int:
                case SL.ShaderPropertyKind.Range:
                    property.Kind = node.Kind == SL.ShaderPropertyKind.Range ? ShaderPropertyKind.Range : ShaderPropertyKind.Float;
                    float value = node.Value is SL.ShaderPropertyValueFloatNode number ? number.Number : ((SL.ShaderPropertyValueIntegerNode)node.Value).Number;
                    property.DefaultValue = node.RangeMinMax.HasValue
                        ? new Vector4(value, node.RangeMinMax.Value.Min, node.RangeMinMax.Value.Max, 0) : new Vector4(value, 0, 0, 0);
                    break;
                case SL.ShaderPropertyKind.Integer:
                    property.Kind = ShaderPropertyKind.Integer;
                    property.DefaultInteger = ((SL.ShaderPropertyValueIntegerNode)node.Value).Number;
                    break;
                case SL.ShaderPropertyKind.Vector:
                    property.Kind = ShaderPropertyKind.Vector;
                    SL.ShaderPropertyValueVectorNode vector = (SL.ShaderPropertyValueVectorNode)node.Value;
                    property.DefaultValue = new Vector4(vector.Vector.x, vector.Vector.y, vector.Vector.z, vector.Vector.w);
                    break;
                case SL.ShaderPropertyKind.Color:
                    property.Kind = ShaderPropertyKind.Color;
                    SL.ShaderPropertyValueColorNode color = (SL.ShaderPropertyValueColorNode)node.Value;
                    property.DefaultValue = new Vector4(color.Color.r, color.Color.g, color.Color.b, color.Color.a);
                    break;
                case SL.ShaderPropertyKind.Texture2D: SetTexture(property, node, TextureDimension.Tex2D); break;
                case SL.ShaderPropertyKind.Texture3D: SetTexture(property, node, TextureDimension.Tex3D); break;
                case SL.ShaderPropertyKind.TextureCube: SetTexture(property, node, TextureDimension.Cube); break;
                case SL.ShaderPropertyKind.Texture2DArray: SetTexture(property, node, TextureDimension.Tex2DArray); break;
                case SL.ShaderPropertyKind.TextureCubeArray: SetTexture(property, node, TextureDimension.CubeArray); break;
                default: throw Unsupported(node, "Property type " + node.Kind);
            }
            foreach (string attribute in node.Attributes)
            {
                switch (attribute)
                {
                    case "HideInInspector": property.Flags |= ShaderPropertyFlags.HideInInspector; break;
                    case "PerRendererData": property.Flags |= ShaderPropertyFlags.PerRendererData; break;
                    case "NoScaleOffset": property.Flags |= ShaderPropertyFlags.NoScaleOffset; break;
                    case "Normal": property.Flags |= ShaderPropertyFlags.Normal; break;
                    case "HDR": property.Flags |= ShaderPropertyFlags.HDR; break;
                    case "Gamma": property.Flags |= ShaderPropertyFlags.Gamma; break;
                    case "MainTexture": property.Flags |= ShaderPropertyFlags.MainTexture; break;
                    case "MainColor": property.Flags |= ShaderPropertyFlags.MainColor; break;
                }
            }
            return property;
        }

        private static void SetTexture(ShaderProperty property, SL.ShaderPropertyNode node, TextureDimension dimension)
        {
            property.Kind = ShaderPropertyKind.Texture;
            property.TextureDimension = dimension;
            property.DefaultTexture = ((SL.ShaderPropertyValueTextureNode)node.Value).TextureName;
        }

        private static void ApplyCommands(IEnumerable<SL.ShaderLabCommandNode> commands, ShaderPass pass, ShaderDefinition definition)
        {
            foreach (SL.ShaderLabCommandNode command in commands)
            {
                switch (command)
                {
                    case SL.ShaderLabCommandTagsNode tags:
                        foreach (KeyValuePair<string, string> tag in tags.Tags) (definition?.Tags ?? pass.Tags)[tag.Key] = tag.Value;
                        break;
                    case SL.ShaderLabCommandLodNode lod when definition != null: definition.Lod = lod.LodLevel; break;
                    case SL.ShaderLabCommandNameNode name: pass.Name = name.Name; break;
                    case SL.ShaderLabCommandCullNode cull: pass.Cull = (UnityEngine.Rendering.CullMode)Literal(cull.Mode, command); break;
                    case SL.ShaderLabCommandZWriteNode depth: pass.DepthWrite = Literal(depth.Enabled, command); break;
                    case SL.ShaderLabCommandZTestNode test:
                        SL.ComparisonMode comparison = Literal(test.Mode, command);
                        pass.DepthTest = comparison == SL.ComparisonMode.Off ? CompareFunction.Always : (CompareFunction)comparison;
                        break;
                    case SL.ShaderLabCommandZClipNode clip: pass.DepthClip = Literal(clip.Enabled, command); break;
                    case SL.ShaderLabCommandAlphaToMaskNode alpha: pass.AlphaToMask = Literal(alpha.Enabled, command); break;
                    case SL.ShaderLabCommandOffsetNode offset:
                        pass.OffsetFactor = Literal(offset.Factor, command); pass.OffsetUnits = Literal(offset.Units, command); break;
                    case SL.ShaderLabCommandColorMaskNode mask:
                        if (mask.RenderTarget != 0 || mask.Tokens.Count > 2) throw Unsupported(command, "Separate render-target ColorMask");
                        pass.ColorMask = ColorMask(Literal(mask.Mask, command), command); break;
                    case SL.ShaderLabCommandBlendNode blend: ApplyBlend(blend, pass); break;
                    case SL.ShaderLabCommandBlendOpNode operation:
                        pass.BlendOperation = (UnityEngine.Rendering.BlendOp)Literal(operation.BlendOp, command);
                        pass.AlphaBlendOperation = operation.BlendOpAlpha.HasValue ? (UnityEngine.Rendering.BlendOp)Literal(operation.BlendOpAlpha.Value, command) : pass.BlendOperation;
                        break;
                    case SL.ShaderLabCommandStencilNode stencil: ApplyStencil(stencil, pass.Stencil); break;
                    case SL.ShaderLabCommandLightingNode lighting when !Literal(lighting.Enabled, command): break;
                    case SL.ShaderLabCommandFogNode fog when !fog.Enabled: break;
                    default: throw Unsupported(command, command.Tokens[0].Identifier ?? command.Tokens[0].Kind.ToString().Replace("Keyword", ""));
                }
            }
        }

        private static void ApplyBlend(SL.ShaderLabCommandBlendNode node, ShaderPass pass)
        {
            if (node.RenderTarget != 0 || node.Tokens[1].Kind == SL.TokenKind.IntegerLiteralToken) throw Unsupported(node, "Separate render-target blending");
            pass.SourceBlend = node.Enabled ? Blend(Literal(node.SourceFactorRGB.Value, node)) : BlendMode.One;
            pass.DestinationBlend = node.Enabled ? Blend(Literal(node.DestinationFactorRGB.Value, node)) : BlendMode.Zero;
            pass.SourceAlphaBlend = node.SourceFactorAlpha.HasValue ? Blend(Literal(node.SourceFactorAlpha.Value, node)) : pass.SourceBlend;
            pass.DestinationAlphaBlend = node.DestinationFactorAlpha.HasValue ? Blend(Literal(node.DestinationFactorAlpha.Value, node)) : pass.DestinationBlend;
        }

        private static BlendMode Blend(SL.BlendFactor value)
        {
            switch (value)
            {
                case SL.BlendFactor.One: return BlendMode.One;
                case SL.BlendFactor.Zero: return BlendMode.Zero;
                case SL.BlendFactor.SrcColor: return BlendMode.SrcColor;
                case SL.BlendFactor.SrcAlpha: return BlendMode.SrcAlpha;
                case SL.BlendFactor.SrcAlphaSaturate: return BlendMode.SrcAlphaSaturate;
                case SL.BlendFactor.DstColor: return BlendMode.DstColor;
                case SL.BlendFactor.DstAlpha: return BlendMode.DstAlpha;
                case SL.BlendFactor.OneMinusSrcColor: return BlendMode.OneMinusSrcColor;
                case SL.BlendFactor.OneMinusSrcAlpha: return BlendMode.OneMinusSrcAlpha;
                case SL.BlendFactor.OneMinusDstColor: return BlendMode.OneMinusDstColor;
                case SL.BlendFactor.OneMinusDstAlpha: return BlendMode.OneMinusDstAlpha;
                default: throw new NotSupportedException("Unsupported blend factor: " + value);
            }
        }

        private static ColorWriteMask ColorMask(string text, SL.ShaderLabSyntaxNode node)
        {
            if (text == "0") return 0;
            ColorWriteMask mask = 0;
            foreach (char channel in text.ToUpperInvariant())
                switch (channel)
                {
                    case 'R': mask |= ColorWriteMask.Red; break;
                    case 'G': mask |= ColorWriteMask.Green; break;
                    case 'B': mask |= ColorWriteMask.Blue; break;
                    case 'A': mask |= ColorWriteMask.Alpha; break;
                    default: throw Unsupported(node, "ColorMask " + text);
                }
            return mask;
        }

        private static void ApplyStencil(SL.ShaderLabCommandStencilNode node, ShaderStencil stencil)
        {
            stencil.Reference = Literal(node.Ref, node); stencil.ReadMask = Literal(node.ReadMask, node); stencil.WriteMask = Literal(node.WriteMask, node);
            stencil.FrontComparison = (CompareFunction)Literal(node.ComparisonOperationFront, node);
            stencil.BackComparison = (CompareFunction)Literal(node.ComparisonOperationBack, node);
            stencil.FrontPass = (UnityEngine.Rendering.StencilOp)Literal(node.PassOperationFront, node);
            stencil.FrontFail = (UnityEngine.Rendering.StencilOp)Literal(node.FailOperationFront, node);
            stencil.FrontDepthFail = (UnityEngine.Rendering.StencilOp)Literal(node.ZFailOperationFront, node);
            stencil.BackPass = (UnityEngine.Rendering.StencilOp)Literal(node.PassOperationBack, node);
            stencil.BackFail = (UnityEngine.Rendering.StencilOp)Literal(node.FailOperationBack, node);
            stencil.BackDepthFail = (UnityEngine.Rendering.StencilOp)Literal(node.ZFailOperationBack, node);
        }

        private static T Literal<T>(SL.PropertyReferenceOr<T> value, SL.ShaderLabSyntaxNode node)
        {
            if (value.IsPropertyReference) throw Unsupported(node, "Material-controlled render state [" + value.Property + "]; replace it with a literal value");
            return value.Value;
        }

        internal static NotSupportedException Unsupported(SL.ShaderLabSyntaxNode node, string feature)
        { return new NotSupportedException(node.Span.FileName + " " + node.Span.Start + ": " + feature + " is not supported by runtime ShaderLab compilation."); }
    }
}
