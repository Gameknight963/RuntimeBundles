using System;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

namespace RuntimeBundles
{
    public static class Shaders
    {
        /// <summary>Create a single-pass unlit Shader on Unity's main thread.</summary>
        public static Shader Create(string hlsl, string name = "runtime-shader", string vertexEntry = "Vert", string fragmentEntry = "Frag")
        {
            return Create(new ShaderDefinition
            {
                Passes = new[] { new ShaderPass { Source = hlsl, VertexEntry = vertexEntry, FragmentEntry = fragmentEntry } }
            }, name);
        }

        public static Shader Create(ShaderDefinition definition, string name = "runtime-shader")
        {
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11 && SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D12)
                throw new PlatformNotSupportedException("Runtime Shader creation currently requires Windows D3D11 or D3D12.");
            byte[] bytes = ShaderBundleBuilder.Build(Application.unityVersion, name, definition);
            AssetBundle bundle = AssetBundle.LoadFromMemory(bytes);
            if (bundle == null) throw new InvalidOperationException("Unity rejected the generated Shader bundle.");
            try
            {
                Shader shader = bundle.LoadAsset<Shader>(ShaderBundleBuilder.Address);
                if (shader == null || !shader.isSupported) throw new InvalidOperationException("Unity could not create a supported Shader from the generated asset.");
                bundle.Unload(false);
                return shader;
            }
            catch { bundle.Unload(true); throw; }
        }

        public static AssetCreationRequest<Shader> CreateAsync(ShaderDefinition definition, string name = "runtime-shader", CancellationToken cancellation = default)
        {
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11 && SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D12)
                throw new PlatformNotSupportedException("Runtime Shader creation currently requires Windows D3D11 or D3D12.");
            string version = Application.unityVersion;
            if (definition == null) throw new ArgumentNullException(nameof(definition));
            ShaderDefinition snapshot = definition.Snapshot();
            return new AssetCreationRequest<Shader>(() => ShaderBundleBuilder.Build(version, name, snapshot),
                ShaderBundleBuilder.Address, UnloadBundle, cancellation);
        }

        public static AssetCreationRequest<Shader> CreateAsync(string hlsl, string name = "runtime-shader", string vertexEntry = "Vert", string fragmentEntry = "Frag", CancellationToken cancellation = default)
        {
            return CreateAsync(new ShaderDefinition
            {
                Passes = new[] { new ShaderPass { Source = hlsl, VertexEntry = vertexEntry, FragmentEntry = fragmentEntry } }
            }, name, cancellation);
        }

        private static void UnloadBundle(Shader shader, AssetBundle bundle) { bundle.Unload(false); }

        /// <summary>Destroy the supplied Shader immediately. Destroy materials using it first.</summary>
        public static bool Release(Shader shader)
        {
            if (shader == null) return false;
            UnityEngine.Object.DestroyImmediate(shader);
            return true;
        }
    }
}
