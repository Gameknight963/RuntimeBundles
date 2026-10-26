using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

namespace RuntimeBundles
{
    public static class ComputeShaders
    {
        private static readonly Dictionary<ComputeShader, AssetBundle> bundles = new();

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
                Retain(shader, bundle);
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
            return new AssetCreationRequest<ComputeShader>(() => ComputeShaderBundleBuilder.Build(version, name, snapshot), ComputeShaderBundleBuilder.Address, Retain, cancellation);
        }

        public static bool Release(ComputeShader shader)
        {
            if (ReferenceEquals(shader, null) || !bundles.TryGetValue(shader, out AssetBundle bundle)) return false;
            bundles.Remove(shader);
            bundle.Unload(true);
            return true;
        }

        private static void Retain(ComputeShader shader, AssetBundle bundle) { bundles.Add(shader, bundle); }

        private static void RequireSupport()
        {
            if (!SystemInfo.supportsComputeShaders || (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11 && SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D12))
                throw new PlatformNotSupportedException("Runtime ComputeShader creation requires Windows D3D11 or D3D12 with compute support.");
        }
    }
}
