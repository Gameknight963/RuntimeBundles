using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace RuntimeBundles
{
    public static class Shaders
    {
        private static readonly Dictionary<Shader, AssetBundle> bundles = new();

        /// <summary>Create a single-pass unlit Shader on Unity's main thread. Release it when finished.</summary>
        public static Shader Create(string hlsl, string name = "runtime-shader", string vertexEntry = "Vert", string fragmentEntry = "Frag")
        {
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11)
                throw new PlatformNotSupportedException("Runtime Shader creation currently requires Windows D3D11.");
            byte[] bytes = ShaderBundleBuilder.Build(Application.unityVersion, name, hlsl, vertexEntry, fragmentEntry);
            AssetBundle bundle = AssetBundle.LoadFromMemory(bytes);
            if (bundle == null) throw new InvalidOperationException("Unity rejected the generated Shader bundle.");
            try
            {
                Shader shader = bundle.LoadAsset<Shader>(ShaderBundleBuilder.Address);
                if (shader == null || !shader.isSupported) throw new InvalidOperationException("Unity could not create a supported Shader from the generated asset.");
                bundles.Add(shader, bundle);
                return shader;
            }
            catch { bundle.Unload(true); throw; }
        }

        /// <summary>Unload the Shader. Destroy materials using it before calling this.</summary>
        public static bool Release(Shader shader)
        {
            if (ReferenceEquals(shader, null) || !bundles.TryGetValue(shader, out AssetBundle bundle)) return false;
            bundles.Remove(shader);
            bundle.Unload(true);
            return true;
        }
    }
}
