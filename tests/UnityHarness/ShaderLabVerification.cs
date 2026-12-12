using System;
using System.Collections;
using System.IO;
using System.Linq;
using RuntimeBundles;
using UnityEngine;
using UnityEngine.Rendering;

public static class ShaderLabVerification
{
    public static IEnumerator Run(BundleVerification.CaseResult result, int mode)
    {
        IEnumerator test = Test(mode);
        try
        {
            while (true)
            {
                bool next;
                try { next = test.MoveNext(); }
                catch (Exception error) { result.error = error.ToString(); Debug.LogException(error); yield break; }
                if (!next) break;
                yield return test.Current;
            }
            result.passed = true;
        }
        finally { (test as IDisposable)?.Dispose(); }
    }

    private static IEnumerator Test(int mode)
    {
        Shader shader = null;
        Material material = null;
        AssetBundle reference = null;
        RenderTexture target = null;
        Texture2D image = null, texture = null;
        AssetCreationRequest<Shader> request = null;
        RenderTexture previous = RenderTexture.active;
        int baseline = AssetBundle.GetAllLoadedAssetBundles().Count();
        bool cg = mode == 3;
        bool editor = mode == 4;
        try
        {
            string file = Path.Combine(Application.streamingAssetsPath, cg ? "ShaderLabCg.shader" : "ShaderLabReference.shader");
            ShaderLabOptions options = new()
            {
                SourcePath = file,
                IncludeDirectories = new[] { Path.Combine(Application.streamingAssetsPath, "CGIncludes") }
            };
            if (editor)
            {
                reference = AssetBundle.LoadFromFile(Path.Combine(Path.GetDirectoryName(Application.dataPath), "shader-reference", "shaderlab.bundle"));
                shader = reference.LoadAsset<Shader>("assets/shaderlabreference.shader");
            }
            else if (mode == 1 || mode == 2)
            {
                request = mode == 1 ? Shaders.CreateShaderLabAsync(File.ReadAllText(file), options) : Shaders.CreateFromFileAsync(file, options);
                // Verify that async compilation owns an independent copy of include settings.
                options.IncludeDirectories[0] = "missing";
                options.Includes["Includes/ShaderLabColors.hlsl"] = "invalid HLSL";
                yield return request;
                if (request.Error != null) throw request.Error;
                shader = request.Result;
            }
            else shader = Shaders.CreateFromFile(file, options);
            Require(shader != null && shader.isSupported, "ShaderLab asset was not supported.");
            Require(AssetBundle.GetAllLoadedAssetBundles().Count() == baseline + (editor ? 1 : 0), "ShaderLab creation retained a bundle.");
            Require(shader.name == (cg ? "RuntimeBundles/ShaderLabCg" : "RuntimeBundles/ShaderLabReference"), "ShaderLab shader name mismatch.");
            material = new Material(shader);
            target = new RenderTexture(32, 32, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            target.Create();
            image = new Texture2D(32, 32, TextureFormat.RGB24, false, true);
            CheckPixel(material, target, image, new Color(0.2f, 0.7f, 0.4f));
            if (cg) yield break;
            Require(material.passCount == 3 && material.FindPass("write-stencil") == 1 && material.FindPass("read-stencil") == 2, "ShaderLab pass names mismatch.");
            Require(shader.renderQueue == 3010 && material.GetTag("RenderType", false) == "Transparent", "ShaderLab tags mismatch.");
            Require(material.GetInteger("_Index") == -7 && Math.Abs(material.GetFloat("_Gain") - 1) < 0.001f, "ShaderLab property defaults mismatch.");
            Require(shader.GetPropertyType(1) == ShaderPropertyType.Range && shader.GetPropertyRangeLimits(1) == new Vector2(0, 2), "ShaderLab range metadata mismatch.");
            Require((shader.GetPropertyFlags(2) & ShaderPropertyFlags.NoScaleOffset) != 0 && (shader.GetPropertyFlags(3) & ShaderPropertyFlags.HDR) != 0, "ShaderLab attributes mismatch.");
            material.EnableKeyword("RED");
            CheckPixel(material, target, image, new Color(0.8f, 0.1f, 0.2f));
            material.DisableKeyword("RED"); material.EnableKeyword("BLUE");
            CheckPixel(material, target, image, new Color(0.1f, 0.2f, 0.9f));
            if (!editor)
            {
                material.EnableKeyword("EXTRA");
                CheckPixel(material, target, image, new Color(0.05f, 0.1f, 0.45f));
                material.DisableKeyword("EXTRA");
            }
            material.SetFloat("_Gain", 0.5f);
            CheckPixel(material, target, image, new Color(0.05f, 0.1f, 0.45f));
            material.SetFloat("_Gain", 1);
            texture = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
            texture.SetPixels(new[] { Color.red, Color.red, Color.red, Color.red }); texture.Apply();
            material.SetTexture("_MainTex", texture);
            CheckPixel(material, target, image, new Color(0.1f, 0, 0));
            material.SetTexture("_MainTex", Texture2D.whiteTexture);
            RenderTexture.active = target;
            GL.Clear(true, true, Color.black);
            Draw(material, target, 2);
            Require(Pixel(target, image).maxColorComponent < 0.02f, "Stencil test passed before a write.");
            Draw(material, target, 1);
            Draw(material, target, 2);
            Color stencil = Pixel(target, image);
            Require(Math.Abs(stencil.r - 0.2f) < 0.02f && Math.Abs(stencil.g - 0.7f) < 0.02f && Math.Abs(stencil.b - 0.4f) < 0.02f,
                "Stencil read or pass-specific keyword selection failed: " + stencil);
        }
        finally
        {
            RenderTexture.active = previous;
            if (material != null) UnityEngine.Object.DestroyImmediate(material);
            if (reference != null) reference.Unload(true);
            else Shaders.Release(shader);
            request?.Cancel();
            if (target != null) { target.Release(); UnityEngine.Object.DestroyImmediate(target); }
            if (image != null) UnityEngine.Object.DestroyImmediate(image);
            if (texture != null) UnityEngine.Object.DestroyImmediate(texture);
        }
    }

    private static void CheckPixel(Material material, RenderTexture target, Texture2D image, Color expected)
    {
        RenderTexture.active = target;
        GL.Clear(true, true, Color.black);
        Draw(material, target, 0);
        Color pixel = Pixel(target, image);
        Require(Math.Abs(pixel.r - expected.r) < 0.02f && Math.Abs(pixel.g - expected.g) < 0.02f && Math.Abs(pixel.b - expected.b) < 0.02f,
            "ShaderLab rendered " + pixel + "; expected " + expected);
    }

    private static void Draw(Material material, RenderTexture target, int pass)
    { Graphics.Blit(material.GetTexture("_MainTex") ?? Texture2D.whiteTexture, target, material, pass); }

    private static Color Pixel(RenderTexture target, Texture2D image)
    {
        RenderTexture.active = target;
        image.ReadPixels(new Rect(0, 0, 32, 32), 0, 0); image.Apply();
        return image.GetPixel(16, 16);
    }

    private static void Require(bool condition, string message)
    { if (!condition) throw new Exception(message); }
}
