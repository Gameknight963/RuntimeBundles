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

    private static void CheckPixel(Material material, RenderTexture target, Texture2D image, Color expected)
    {
        RenderTexture.active = target;
        GL.Clear(false, true, Color.black);
        Graphics.Blit(Texture2D.whiteTexture, target, material, 0);
        RenderTexture.active = target;
        image.ReadPixels(new Rect(0, 0, 32, 32), 0, 0); image.Apply();
        Color actual = image.GetPixel(16, 16);
        if (Math.Abs(actual.r - expected.r) > 0.02f || Math.Abs(actual.g - expected.g) > 0.02f || Math.Abs(actual.b - expected.b) > 0.02f)
            throw new Exception("Concurrent Shader rendered " + actual + "; expected " + expected);
    }
}
