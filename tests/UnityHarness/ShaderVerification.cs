using System;
using System.IO;
using RuntimeBundles;
using UnityEngine;

public static class ShaderVerification
{
    public const string Source = @"
float4 Vert(float4 position : POSITION) : SV_POSITION { return float4(position.xy * 2.0 - 1.0, 0.0, 1.0); }
float4 Frag() : SV_Target { return float4(0.2, 0.7, 0.4, 1.0); }
";

    public static void Run(BundleVerification.CaseResult result, bool red, bool reference = false)
    {
        Shader shader = null;
        Material material = null;
        RenderTexture target = null;
        Texture2D image = null;
        AssetBundle referenceBundle = null;
        RenderTexture previous = RenderTexture.active;
        try
        {
            string source = red ? Source.Replace("0.2, 0.7, 0.4", "0.8, 0.1, 0.2") : Source;
            string name = red ? "runtime-red" : "runtime-green";
            byte[] bytes = reference
                ? File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(Application.dataPath), "shader-reference", "shader.bundle"))
                : ShaderBundleBuilder.Build(Application.unityVersion, name, source);
            string directory = Path.Combine(Path.GetDirectoryName(Application.dataPath), "generated");
            Directory.CreateDirectory(directory);
            File.WriteAllBytes(Path.Combine(directory, name + ".bundle"), bytes);
            result.bundleBytes = bytes.Length;
            if (reference)
            {
                referenceBundle = AssetBundle.LoadFromMemory(bytes);
                shader = referenceBundle.LoadAsset<Shader>("assets/referenceshader.shader");
                name = "RuntimeBundles/Reference";
            }
            else shader = Shaders.Create(source, name);
            if (shader.name != name || !shader.isSupported) throw new Exception("Shader metadata or support mismatch.");
            material = new Material(shader);
            if (material.passCount != 1) throw new Exception("Expected exactly one Shader pass.");
            target = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            target.Create();
            RenderTexture.active = target;
            GL.Clear(false, true, Color.black);
            Graphics.Blit(Texture2D.whiteTexture, target, material, 0);
            RenderTexture.active = target;
            image = new Texture2D(32, 32, TextureFormat.RGB24, false, true);
            image.ReadPixels(new Rect(0, 0, 32, 32), 0, 0); image.Apply();
            Color pixel = image.GetPixel(16, 16);
            File.WriteAllBytes(Path.Combine(directory, reference ? "editor-reference.png" : name + ".png"), image.EncodeToPNG());
            Color expected = red ? new Color(0.8f, 0.1f, 0.2f) : new Color(0.2f, 0.7f, 0.4f);
            if (Math.Abs(pixel.r - expected.r) > 0.02f || Math.Abs(pixel.g - expected.g) > 0.02f || Math.Abs(pixel.b - expected.b) > 0.02f)
                throw new Exception("Runtime Shader rendered " + pixel + "; expected " + expected);
            UnityEngine.Object.DestroyImmediate(material); material = null;
            if (!reference && (!Shaders.Release(shader) || Shaders.Release(shader) || shader != null)) throw new Exception("Shader lifetime cleanup failed.");
            shader = null;
            result.passed = true;
        }
        catch (Exception ex) { result.error = ex.ToString(); Debug.LogException(ex); }
        finally
        {
            RenderTexture.active = previous;
            if (material != null) UnityEngine.Object.DestroyImmediate(material);
            Shaders.Release(shader);
            if (referenceBundle != null) referenceBundle.Unload(true);
            if (target != null) { target.Release(); UnityEngine.Object.DestroyImmediate(target); }
            if (image != null) UnityEngine.Object.DestroyImmediate(image);
        }
    }

    public static void RunConcurrent(BundleVerification.CaseResult result)
    {
        Shader green = null, red = null;
        Material greenMaterial = null, redMaterial = null;
        RenderTexture target = null;
        Texture2D image = null;
        RenderTexture previous = RenderTexture.active;
        try
        {
            green = Shaders.Create(Source, "shared-name");
            red = Shaders.Create(Source.Replace("0.2, 0.7, 0.4", "0.8, 0.1, 0.2"), "shared-name");
            if (green == red) throw new Exception("Separate Shader assets share an instance.");
            greenMaterial = new Material(green);
            redMaterial = new Material(red);
            target = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            target.Create();
            image = new Texture2D(32, 32, TextureFormat.RGB24, false, true);
            CheckPixel(greenMaterial, target, image, new Color(0.2f, 0.7f, 0.4f));
            CheckPixel(redMaterial, target, image, new Color(0.8f, 0.1f, 0.2f));
            UnityEngine.Object.DestroyImmediate(greenMaterial); greenMaterial = null;
            if (!Shaders.Release(green)) throw new Exception("First Shader could not be released.");
            green = null;
            CheckPixel(redMaterial, target, image, new Color(0.8f, 0.1f, 0.2f));
            result.passed = true;
        }
        catch (Exception ex) { result.error = ex.ToString(); Debug.LogException(ex); }
        finally
        {
            RenderTexture.active = previous;
            if (greenMaterial != null) UnityEngine.Object.DestroyImmediate(greenMaterial);
            if (redMaterial != null) UnityEngine.Object.DestroyImmediate(redMaterial);
            Shaders.Release(green); Shaders.Release(red);
            if (target != null) { target.Release(); UnityEngine.Object.DestroyImmediate(target); }
            if (image != null) UnityEngine.Object.DestroyImmediate(image);
        }
    }

    public static void RunBindingParts(BundleVerification.CaseResult result, int part)
    {
        Shader shader = null;
        try
        {
            string source = part == 0 ? "float4 Tint; " + Source.Replace("return float4(0.2, 0.7, 0.4, 1.0);", "return Tint;") :
                part == 1 ? "Texture2D _MainTex; SamplerState sampler_MainTex; " + Source.Replace("return float4(0.2, 0.7, 0.4, 1.0);", "return _MainTex.Sample(sampler_MainTex, float2(0.5,0.5));") : Source;
            ShaderDefinition definition = new() { Passes = part == 2 ? new[] { new ShaderPass { Source = source }, new ShaderPass { Source = source } } : new[] { new ShaderPass { Source = source } } };
            shader = Shaders.Create(definition, "binding-part-" + part);
            result.passed = shader.isSupported;
        }
        catch (Exception ex) { result.error = ex.ToString(); Debug.LogException(ex); }
        finally { Shaders.Release(shader); }
    }

    public static void RunBindings(BundleVerification.CaseResult result)
    {
        Shader shader = null;
        Material material = null;
        RenderTexture target = null;
        Texture2D image = null, texture = null;
        RenderTexture previous = RenderTexture.active;
        try
        {
            const string source = @"
cbuffer MaterialData : register(b2) { float4 _Tint; float _Scale; float4x4 _Transform; };
Texture2D _MainTex : register(t3);
SamplerState sampler_MainTex : register(s2);
struct Input { float4 position : POSITION; float2 uv : TEXCOORD0; };
struct Output { float4 position : SV_POSITION; float2 uv : TEXCOORD0; };
Output Vert(Input input) {
    Output output;
    output.position = mul(_Transform, float4((input.position.xy * 2 - 1) * _Scale, 0, 1));
    output.uv = input.uv;
    return output;
}
float4 Frag(Output input) : SV_Target { return _MainTex.Sample(sampler_MainTex, input.uv) * _Tint; }
";
            ShaderDefinition definition = new()
            {
                Properties = new[]
                {
                    new ShaderProperty { Name = "_Tint", Kind = ShaderPropertyKind.Vector, DefaultValue = new Vector4(0.5f, 0.25f, 0.75f, 1) },
                    new ShaderProperty { Name = "_Scale", DefaultValue = Vector4.one },
                    new ShaderProperty { Name = "_MainTex", Kind = ShaderPropertyKind.Texture }
                },
                Passes = new[] { new ShaderPass { Source = source, Name = "textured" }, new ShaderPass { Source = Source, Name = "second" } }
            };
            File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(Application.dataPath), "generated", "bindings.bundle"), ShaderBundleBuilder.Build(Application.unityVersion, "bindings", definition));
            shader = Shaders.Create(definition, "bindings");
            material = new Material(shader);
            if (material.passCount != 2 || material.FindPass("second") != 1 || !material.HasProperty("_Tint"))
                throw new Exception("Passes or material properties missing.");
            material.SetMatrix("_Transform", Matrix4x4.identity);
            target = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            target.Create();
            image = new Texture2D(32, 32, TextureFormat.RGB24, false, true);
            CheckPixel(material, target, image, new Color(0.5f, 0.25f, 0.75f));
            material.SetVector("_Tint", new Vector4(0.2f, 0.7f, 0.4f, 1));
            CheckPixel(material, target, image, new Color(0.2f, 0.7f, 0.4f));
            texture = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
            texture.SetPixels(new[] { Color.red, Color.red, Color.red, Color.red }); texture.Apply();
            Graphics.Blit(texture, target, material, 0);
            RenderTexture.active = target;
            image.ReadPixels(new Rect(0, 0, 32, 32), 0, 0); image.Apply();
            Color pixel = image.GetPixel(16, 16);
            if (Math.Abs(pixel.r - 0.2f) > 0.02f || pixel.g > 0.02f || pixel.b > 0.02f)
                throw new Exception("Texture binding rendered " + pixel);
            result.passed = true;
        }
        catch (Exception ex) { result.error = ex.ToString(); Debug.LogException(ex); }
        finally
        {
            RenderTexture.active = previous;
            if (material != null) UnityEngine.Object.DestroyImmediate(material);
            Shaders.Release(shader);
            if (target != null) { target.Release(); UnityEngine.Object.DestroyImmediate(target); }
            if (image != null) UnityEngine.Object.DestroyImmediate(image);
            if (texture != null) UnityEngine.Object.DestroyImmediate(texture);
        }
    }

    public static void RunVariantsAndState(BundleVerification.CaseResult result)
    {
        Shader shader = null;
        Material material = null;
        RenderTexture target = null;
        Texture2D image = null;
        RenderTexture previous = RenderTexture.active;
        try
        {
            string source = Source.Replace("return float4(0.2, 0.7, 0.4, 1.0);", @"
#if defined(RED)
    return float4(0.8, 0.1, 0.2, 0.5);
#elif defined(BLUE)
    return float4(0.1, 0.2, 0.9, 0.5);
#else
    return float4(0.2, 0.7, 0.4, 0.5);
#endif
");
            shader = Shaders.Create(new ShaderDefinition
            {
                Keywords = new[] { "RED", "BLUE" },
                RenderQueue = 3000,
                Passes = new[]
                {
                    new ShaderPass { Source = source },
                    new ShaderPass { Source = source, SourceBlend = UnityEngine.Rendering.BlendMode.SrcAlpha, DestinationBlend = UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha },
                    new ShaderPass { Source = source, ColorMask = UnityEngine.Rendering.ColorWriteMask.Red },
                    new ShaderPass { Source = source, DepthTest = UnityEngine.Rendering.CompareFunction.Never }
                }
            }, "variants-and-state");
            material = new Material(shader);
            if (shader.renderQueue != 3000) throw new Exception("Render queue mismatch: " + shader.renderQueue);
            target = new RenderTexture(32, 32, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            target.Create();
            image = new Texture2D(32, 32, TextureFormat.RGB24, false, true);
            CheckPixel(material, target, image, new Color(0.2f, 0.7f, 0.4f));
            material.EnableKeyword("RED");
            CheckPixel(material, target, image, new Color(0.8f, 0.1f, 0.2f));
            material.EnableKeyword("BLUE");
            CheckPixel(material, target, image, new Color(0.8f, 0.1f, 0.2f));
            material.DisableKeyword("RED");
            CheckPixel(material, target, image, new Color(0.1f, 0.2f, 0.9f));
            material.DisableKeyword("BLUE");
            CheckPixel(material, target, image, new Color(0.1f, 0.35f, 0.2f), 1);
            CheckPixel(material, target, image, new Color(0.2f, 0, 0), 2);
            CheckPixel(material, target, image, Color.black, 3);
            result.passed = true;
        }
        catch (Exception ex) { result.error = ex.ToString(); Debug.LogException(ex); }
        finally
        {
            RenderTexture.active = previous;
            if (material != null) UnityEngine.Object.DestroyImmediate(material);
            Shaders.Release(shader);
            if (target != null) { target.Release(); UnityEngine.Object.DestroyImmediate(target); }
            if (image != null) UnityEngine.Object.DestroyImmediate(image);
        }
    }

    public static void RunMesh(BundleVerification.CaseResult result)
    {
        Shader shader = null;
        Material material = null;
        Mesh mesh = null;
        RenderTexture target = null;
        Texture2D image = null;
        RenderTexture previous = RenderTexture.active;
        try
        {
            const string source = @"
float4x4 unity_ObjectToWorld;
struct Input { float4 position:POSITION; float3 normal:NORMAL; float4 tangent:TANGENT; float4 color:COLOR; float2 uv:TEXCOORD0; float2 uv2:TEXCOORD1; };
struct Output { float4 position:SV_POSITION; float4 color:COLOR; };
Output Vert(Input input) {
    Output output;
    output.position = mul(unity_ObjectToWorld, input.position);
    output.color = float4(input.normal.x, input.tangent.y, input.color.b, 1) + float4(input.uv, input.uv2.x, 0) * 0.1;
    return output;
}
float4 Frag(Output input):SV_Target { return input.color; }
";
            shader = Shaders.Create(source, "mesh-inputs");
            material = new Material(shader);
            mesh = new Mesh
            {
                vertices = new[] { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(1, 1, 0), new Vector3(0, 1, 0) },
                triangles = new[] { 0, 1, 2, 0, 2, 3 },
                normals = new[] { new Vector3(0.2f, 0, 0), new Vector3(0.2f, 0, 0), new Vector3(0.2f, 0, 0), new Vector3(0.2f, 0, 0) },
                tangents = new[] { new Vector4(0, 0.7f, 0, 1), new Vector4(0, 0.7f, 0, 1), new Vector4(0, 0.7f, 0, 1), new Vector4(0, 0.7f, 0, 1) },
                colors = new[] { new Color(0, 0, 0.4f), new Color(0, 0, 0.4f), new Color(0, 0, 0.4f), new Color(0, 0, 0.4f) },
                uv = new[] { Vector2.one * 0.5f, Vector2.one * 0.5f, Vector2.one * 0.5f, Vector2.one * 0.5f },
                uv2 = new[] { Vector2.one * 0.5f, Vector2.one * 0.5f, Vector2.one * 0.5f, Vector2.one * 0.5f }
            };
            target = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            target.Create();
            RenderTexture.active = target;
            GL.Clear(false, true, Color.black);
            material.SetPass(0);
            Graphics.DrawMeshNow(mesh, Matrix4x4.TRS(new Vector3(-1, -1, 0), Quaternion.identity, new Vector3(2, 2, 1)));
            image = new Texture2D(32, 32, TextureFormat.RGB24, false, true);
            image.ReadPixels(new Rect(0, 0, 32, 32), 0, 0); image.Apply();
            Color pixel = image.GetPixel(16, 16);
            if (Math.Abs(pixel.r - 0.25f) > 0.02f || Math.Abs(pixel.g - 0.75f) > 0.02f || Math.Abs(pixel.b - 0.45f) > 0.02f)
                throw new Exception("Mesh channels or built-in transform rendered " + pixel);
            result.passed = true;
        }
        catch (Exception ex) { result.error = ex.ToString(); Debug.LogException(ex); }
        finally
        {
            RenderTexture.active = previous;
            if (material != null) UnityEngine.Object.DestroyImmediate(material);
            Shaders.Release(shader);
            if (mesh != null) UnityEngine.Object.DestroyImmediate(mesh);
            if (target != null) { target.Release(); UnityEngine.Object.DestroyImmediate(target); }
            if (image != null) UnityEngine.Object.DestroyImmediate(image);
        }
    }

    public static void RunMoreBindings(BundleVerification.CaseResult result)
    {
        Shader shader = null;
        Material material = null;
        RenderTexture target = null;
        Texture2D image = null;
        RenderTexture previous = RenderTexture.active;
        try
        {
            string source = "cbuffer Values : register(b1) { int _Index; float4 _Values[2]; }; cbuffer Transform : register(b3) { float4x4 _Matrix; }; " +
                Source.Replace("return float4(0.2, 0.7, 0.4, 1.0);", "return mul(_Matrix, _Values[_Index]);");
            shader = Shaders.Create(new ShaderDefinition
            {
                Properties = new[]
                {
                    new ShaderProperty { Name = "_Index", Kind = ShaderPropertyKind.Integer, DefaultInteger = 1 },
                    new ShaderProperty { Name = "_Max", Kind = ShaderPropertyKind.Integer, DefaultInteger = int.MaxValue },
                    new ShaderProperty { Name = "_Min", Kind = ShaderPropertyKind.Integer, DefaultInteger = int.MinValue }
                },
                Passes = new[] { new ShaderPass { Source = source } }
            });
            material = new Material(shader);
            if (material.GetInteger("_Index") != 1) throw new Exception("Integer property default mismatch: " + material.GetInteger("_Index"));
            if (material.GetInteger("_Max") != int.MaxValue || material.GetInteger("_Min") != int.MinValue)
                throw new Exception("Integer property defaults lost precision.");
            material.SetVectorArray("_Values", new[] { new Vector4(0.8f, 0.1f, 0.2f, 1), new Vector4(0.2f, 0.7f, 0.4f, 1) });
            material.SetMatrix("_Matrix", Matrix4x4.identity);
            target = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            target.Create();
            image = new Texture2D(32, 32, TextureFormat.RGB24, false, true);
            CheckPixel(material, target, image, new Color(0.2f, 0.7f, 0.4f));
            material.SetInteger("_Index", 0);
            material.SetMatrix("_Matrix", Matrix4x4.Scale(new Vector3(0.5f, 1, 1)));
            CheckPixel(material, target, image, new Color(0.4f, 0.1f, 0.2f));
            Color expected = new(0.3f, 0.6f, 0.8f, 1);
            Color[] pixels = new Color[8];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = expected;
            Texture3D volume = new(2, 2, 2, TextureFormat.RGBA32, false);
            try
            {
                volume.SetPixels(pixels); volume.Apply();
                CheckTextureDimension(volume, "Texture3D", "float3(0.5,0.5,0.5)", UnityEngine.Rendering.TextureDimension.Tex3D, target, image, expected);
            }
            finally { UnityEngine.Object.DestroyImmediate(volume); }
            Cubemap cube = new(2, TextureFormat.RGBA32, false);
            try
            {
                Color[] face = new[] { expected, expected, expected, expected };
                for (int i = 0; i < 6; i++) cube.SetPixels(face, (CubemapFace)i);
                cube.Apply();
                CheckTextureDimension(cube, "TextureCube", "float3(1,0,0)", UnityEngine.Rendering.TextureDimension.Cube, target, image, expected);
            }
            finally { UnityEngine.Object.DestroyImmediate(cube); }
            Texture2DArray array = new(2, 2, 2, TextureFormat.RGBA32, false, true);
            try
            {
                array.SetPixels(new[] { Color.red, Color.red, Color.red, Color.red }, 0);
                array.SetPixels(new[] { expected, expected, expected, expected }, 1); array.Apply();
                CheckTextureDimension(array, "Texture2DArray", "float3(0.5,0.5,1)", UnityEngine.Rendering.TextureDimension.Tex2DArray, target, image, expected);
            }
            finally { UnityEngine.Object.DestroyImmediate(array); }
            result.passed = true;
        }
        catch (Exception ex) { result.error = ex.ToString(); Debug.LogException(ex); }
        finally
        {
            RenderTexture.active = previous;
            if (material != null) UnityEngine.Object.DestroyImmediate(material);
            Shaders.Release(shader);
            if (target != null) { target.Release(); UnityEngine.Object.DestroyImmediate(target); }
            if (image != null) UnityEngine.Object.DestroyImmediate(image);
        }
    }

    private static void CheckTextureDimension(Texture texture, string type, string coordinate, UnityEngine.Rendering.TextureDimension dimension, RenderTexture target, Texture2D image, Color expected)
    {
        Shader shader = null;
        Material material = null;
        try
        {
            string source = type + " _Data; SamplerState sampler_Data; " + Source.Replace("return float4(0.2, 0.7, 0.4, 1.0);", "return _Data.Sample(sampler_Data, " + coordinate + ");");
            shader = Shaders.Create(new ShaderDefinition
            {
                Properties = new[] { new ShaderProperty { Name = "_Data", Kind = ShaderPropertyKind.Texture, TextureDimension = dimension } },
                Passes = new[] { new ShaderPass { Source = source } }
            });
            material = new Material(shader);
            material.SetTexture("_Data", texture);
            CheckPixel(material, target, image, expected);
        }
        finally { if (material != null) UnityEngine.Object.DestroyImmediate(material); Shaders.Release(shader); }
    }

    private static void CheckPixel(Material material, RenderTexture target, Texture2D image, Color expected, int pass = 0)
    {
        RenderTexture.active = target;
        GL.Clear(false, true, Color.black);
        Graphics.Blit(Texture2D.whiteTexture, target, material, pass);
        RenderTexture.active = target;
        image.ReadPixels(new Rect(0, 0, 32, 32), 0, 0); image.Apply();
        Color actual = image.GetPixel(16, 16);
        if (Math.Abs(actual.r - expected.r) > 0.02f || Math.Abs(actual.g - expected.g) > 0.02f || Math.Abs(actual.b - expected.b) > 0.02f)
            throw new Exception("Concurrent Shader rendered " + actual + "; expected " + expected);
    }
}
