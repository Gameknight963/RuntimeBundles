using System;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

namespace RuntimeBundles
{
    public static class ComputeShaders
    {
        public static ComputeShader Create(string hlsl, string name = "runtime-compute", string kernel = "CSMain")
        {
            return Create(new ComputeShaderDefinition { Source = hlsl, Kernels = new[] { kernel } }, name);
        }

        public static ComputeShader Create(ComputeShaderDefinition definition, string name = "runtime-compute")
        {
            RequireSupport();
            byte[] bytes = ComputeShaderBundleBuilder.Build(Application.unityVersion, name, definition);
            AssetBundle bundle = AssetBundle.LoadFromMemory(bytes);
            if (bundle == null) throw new InvalidOperationException("Unity rejected the generated ComputeShader bundle.");
            try
            {
                ComputeShader shader = bundle.LoadAsset<ComputeShader>(ComputeShaderBundleBuilder.Address);
                if (shader == null) throw new InvalidOperationException("Unity could not deserialize the generated ComputeShader.");
                bundle.Unload(false);
                return shader;
            }
            catch { bundle.Unload(true); throw; }
        }

        public static AssetCreationRequest<ComputeShader> CreateAsync(string hlsl, string name = "runtime-compute", string kernel = "CSMain", CancellationToken cancellation = default)
        {
            return CreateAsync(new ComputeShaderDefinition { Source = hlsl, Kernels = new[] { kernel } }, name, cancellation);
        }

        public static AssetCreationRequest<ComputeShader> CreateAsync(ComputeShaderDefinition definition, string name = "runtime-compute", CancellationToken cancellation = default)
        {
            RequireSupport();
            if (definition == null) throw new ArgumentNullException(nameof(definition));
            string version = Application.unityVersion;
            ComputeShaderDefinition snapshot = definition.Snapshot();
            return new AssetCreationRequest<ComputeShader>(() => ComputeShaderBundleBuilder.Build(version, name, snapshot), ComputeShaderBundleBuilder.Address, UnloadBundle, cancellation);
        }

        public static bool Release(ComputeShader shader)
        {
            if (shader == null) return false;
            UnityEngine.Object.DestroyImmediate(shader);
            return true;
        }

        private static void UnloadBundle(ComputeShader shader, AssetBundle bundle) { bundle.Unload(false); }

        private static void RequireSupport()
        {
            if (!SystemInfo.supportsComputeShaders || (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11 && SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D12))
                throw new PlatformNotSupportedException("Runtime ComputeShader creation requires Windows D3D11 or D3D12 with compute support.");
        }
    }
}
