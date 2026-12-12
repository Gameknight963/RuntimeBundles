using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using SL = UnityShaderParser.ShaderLab;

namespace RuntimeBundles
{
    internal static class ShaderLabPrograms
    {
        internal static string[][] Configure(string source, ShaderPass pass, List<string> keywords, SL.ShaderLabSyntaxNode node)
        {
            string scan = StripComments(source);
            scan = Regex.Replace(scan, @"\\\r?\n", " ");
            List<string[]> groups = new();
            string vertex = null, fragment = null;
            int conditional = 0;
            foreach (string line in scan.Split('\n'))
            {
                Match directive = Regex.Match(line, @"^\s*#\s*(\w+)\b(.*)$");
                if (!directive.Success) continue;
                string kind = directive.Groups[1].Value;
                if (kind == "if" || kind == "ifdef" || kind == "ifndef") conditional++;
                if (kind == "endif") conditional--;
                if (kind == "include_with_pragmas") throw ShaderLab.Unsupported(node, "#include_with_pragmas; put Unity pragmas in the shader file");
                if (kind != "pragma") continue;
                if (conditional != 0) throw ShaderLab.Unsupported(node, "Conditional #pragma directives; move pragmas outside #if blocks");
                string[] words = Regex.Split(directive.Groups[2].Value.Trim(), @"\s+");
                string pragma = words[0];
                switch (pragma)
                {
                    case "vertex":
                        if (words.Length != 2 || vertex != null) throw ShaderLab.Unsupported(node, "Missing or duplicate vertex entry point");
                        vertex = words[1]; break;
                    case "fragment":
                        if (words.Length != 2 || fragment != null) throw ShaderLab.Unsupported(node, "Missing or duplicate fragment entry point");
                        fragment = words[1]; break;
                    case "multi_compile":
                    case "shader_feature":
                        string[] choices = words.Skip(1).ToArray();
                        if (choices.Length == 0) throw ShaderLab.Unsupported(node, "Empty keyword pragma");
                        if (pragma == "shader_feature" && choices.Length == 1) choices = new[] { "_", choices[0] };
                        groups.Add(choices);
                        foreach (string choice in choices)
                        {
                            if (choice == "_" || choice == "__") continue;
                            if (!Regex.IsMatch(choice, @"^[A-Za-z_][A-Za-z0-9_]*$")) throw ShaderLab.Unsupported(node, "Invalid keyword " + choice);
                            if (!keywords.Contains(choice)) keywords.Add(choice);
                        }
                        break;
                    case "target":
                        if (words.Length != 2 || !float.TryParse(words[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float target) || float.IsNaN(target) || target < 2 || target > 4)
                            throw ShaderLab.Unsupported(node, "Shader targets above 4.0 or conditional targets");
                        pass.Context.Target = (int)Math.Round(target * 10);
                        break;
                    case "only_renderers":
                        if (!words.Skip(1).Contains("d3d11")) throw ShaderLab.Unsupported(node, "A pass that excludes the D3D11/D3D12 backend");
                        break;
                    case "exclude_renderers":
                        if (words.Skip(1).Contains("d3d11")) throw ShaderLab.Unsupported(node, "A pass that excludes the D3D11/D3D12 backend");
                        break;
                    case "enable_d3d11_debug_symbols": break;
                    case "surface": throw ShaderLab.Unsupported(node, "Surface Shader generation; write explicit vertex/fragment programs");
                    default: throw ShaderLab.Unsupported(node, "#pragma " + pragma);
                }
            }
            if (vertex == null || fragment == null) throw ShaderLab.Unsupported(node, "Programs without #pragma vertex and #pragma fragment");
            pass.VertexEntry = vertex;
            pass.FragmentEntry = fragment;
            // D3DCompile handles HLSL conditionals and includes. Unity-only pragmas are consumed above.
            pass.Source = Regex.Replace(scan, @"(?m)^\s*#\s*pragma[^\r\n]*", "");
            return groups.ToArray();
        }

        internal static int[] Variants(string[][] groups, List<string> keywords)
        {
            List<int> masks = new() { 0 };
            HashSet<string> assigned = new(StringComparer.Ordinal);
            foreach (string[] group in groups)
            {
                List<int> choices = new();
                foreach (string keyword in group)
                {
                    if (keyword == "_" || keyword == "__") { choices.Add(0); continue; }
                    if (!assigned.Add(keyword)) throw new NotSupportedException("Keyword '" + keyword + "' appears in multiple or duplicate pragma choices within one pass.");
                    choices.Add(1 << keywords.IndexOf(keyword));
                }
                List<int> next = new();
                foreach (int mask in masks)
                    foreach (int choice in choices) if (!next.Contains(mask | choice)) next.Add(mask | choice);
                masks = next;
            }
            return masks.ToArray();
        }

        private static string StripComments(string source)
        {
            StringBuilder result = new(source);
            bool quoted = false;
            for (int i = 0; i < source.Length; i++)
            {
                if (quoted)
                {
                    if (source[i] == '\\') i++;
                    else if (source[i] == '"') quoted = false;
                    continue;
                }
                if (source[i] == '"') { quoted = true; continue; }
                if (source[i] != '/' || i + 1 >= source.Length) continue;
                if (source[i + 1] == '/')
                {
                    while (i < source.Length && source[i] != '\n') result[i++] = ' ';
                }
                else if (source[i + 1] == '*')
                {
                    result[i++] = ' '; result[i] = ' ';
                    while (++i < source.Length)
                    {
                        if (source[i] == '*' && i + 1 < source.Length && source[i + 1] == '/')
                        { result[i++] = ' '; result[i] = ' '; break; }
                        if (source[i] != '\r' && source[i] != '\n') result[i] = ' ';
                    }
                }
            }
            return result.ToString();
        }
    }
}
