using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using RuntimeBundles;
using UnityEngine;

public sealed class BundleVerification : MonoBehaviour
{
    public Shader fallbackFindTarget;
    public Shader fallbackFindStandard;
    [Serializable] public sealed class CaseResult
    {
        public string name;
        public bool passed;
        public string error;
        public int bundleBytes;
        public string observation;
    }
    [Serializable] public sealed class RunResult
    {
        public string unityVersion;
        public string platform;
        public string graphicsApi;
        public string scriptingBackend;
        public string startedUtc;
        public bool passed;
        public List<CaseResult> cases = new();
    }

    private IEnumerator Start()
    {
        if (Environment.GetCommandLineArgs().Contains("--mod-test")) yield break;
        string resultPath = Argument("--results");
        if (string.IsNullOrEmpty(resultPath)) { Debug.LogError("Missing --results argument"); Application.Quit(2); yield break; }
        RunResult result = new()
        {
            unityVersion = Application.unityVersion,
            platform = Application.platform.ToString(),
            graphicsApi = SystemInfo.graphicsDeviceType.ToString(),
#if ENABLE_IL2CPP
            scriptingBackend = "IL2CPP",
#else
            scriptingBackend = "Mono",
#endif
            startedUtc = DateTime.UtcNow.ToString("O")
        };
        if (Environment.GetCommandLineArgs().Contains("--fallback-only"))
        {
            yield return FallbackVerification.Run(result);
            WriteResult(result, resultPath);
            yield break;
        }
        TextAssetData[][] cases = new[]
        {
            new[] { Text("assets/hello.txt", "hello", "Generated inside a standalone player") },
            new[] { Text("assets/unicode.txt", "unicode", "Hello \u4e16\u754c \ud83c\udf0d \u00e9\nsecond line\0end") },
            new[] { new TextAssetData("assets/empty.bytes", "empty", new byte[0]) },
            new[] { new TextAssetData("assets/binary.bytes", "binary", Enumerable.Range(0, 256).Select(x => (byte)x).ToArray()) },
            new[] { Text("assets/one.txt", "one", "first"), Text("assets/two.txt", "two", "second"), Text("assets/three.txt", "three", "third") },
            new[] { Text("Assets\\MixedCase.TXT", "mixed", "normalized address") }
        };
        string[] names = { "text", "unicode", "empty", "binary", "multiple-assets", "normalized-address" };
        for (int i = 0; i < cases.Length; i++)
        {
            CaseResult check = new() { name = names[i] };
            result.cases.Add(check);
            byte[] bytes = null;
            try { bytes = TextBundleBuilder.Build(Application.unityVersion, "generated-" + i, cases[i]); check.bundleBytes = bytes.Length; }
            catch (Exception ex) { check.error = ex.ToString(); }
            if (bytes == null) continue;
            // Preserve exact inputs even if native deserialization crashes the process.
            string bundleDirectory = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(resultPath)), "generated");
            Directory.CreateDirectory(bundleDirectory);
            File.WriteAllBytes(Path.Combine(bundleDirectory, names[i] + ".bundle"), bytes);
            AssetBundleCreateRequest request = null;
            try { request = AssetBundle.LoadFromMemoryAsync(bytes); }
            catch (Exception ex) { check.error = ex.ToString(); }
            if (request == null) continue;
            yield return request;
            AssetBundle bundle = request.assetBundle;
            try
            {
                if (bundle == null) throw new Exception("Unity rejected the generated bundle.");
                string[] actualNames = bundle.GetAllAssetNames();
                if (!actualNames.OrderBy(x => x).SequenceEqual(cases[i].Select(a => a.Address).OrderBy(x => x)))
                    throw new Exception("Asset address table mismatch: " + string.Join(", ", actualNames));
                foreach (TextAssetData expected in cases[i])
                {
                    TextAsset actual = bundle.LoadAsset<TextAsset>(expected.Address);
                    if (actual == null) throw new Exception("Missing asset: " + expected.Address);
                    if (actual.name != expected.Name) throw new Exception("Object name mismatch: " + actual.name);
                    if (!actual.bytes.SequenceEqual(expected.Bytes)) throw new Exception("Payload mismatch: " + expected.Address);
                }
                check.passed = true;
            }
            catch (Exception ex) { check.error = ex.ToString(); Debug.LogException(ex); }
            finally { if (bundle != null) bundle.Unload(true); }
        }
        foreach (bool red in new[] { false, true })
        {
            CaseResult shaderCheck = new() { name = red ? "shader-red" : "shader-green" };
            result.cases.Add(shaderCheck);
            ShaderVerification.Run(shaderCheck, red);
        }
        CaseResult shaderReference = new() { name = "shader-editor-reference" };
        result.cases.Add(shaderReference);
        ShaderVerification.Run(shaderReference, false, true);
        CaseResult concurrentShaders = new() { name = "shader-concurrent-lifetime" };
        result.cases.Add(concurrentShaders);
        ShaderVerification.RunConcurrent(concurrentShaders);
        for (int part = 0; part < 3; part++)
        {
            CaseResult bindingPart = new() { name = "shader-binding-part-" + part };
            result.cases.Add(bindingPart);
            ShaderVerification.RunBindingParts(bindingPart, part);
        }
        CaseResult bindings = new() { name = "shader-properties-textures-matrices-multipass" };
        result.cases.Add(bindings);
        ShaderVerification.RunBindings(bindings);
        CaseResult variants = new() { name = "shader-keywords-blending-depth-color-mask-queue" };
        result.cases.Add(variants);
        ShaderVerification.RunVariantsAndState(variants);
        CaseResult mesh = new() { name = "shader-mesh-channels-built-in-transform" };
        result.cases.Add(mesh);
        ShaderVerification.RunMesh(mesh);
        foreach (string fixture in new[] { "red-blue.mp4", "silent.mp4", "mono.mp4" })
        {
            CaseResult videoCheck = new() { name = "video-" + fixture + "-playback-seek-audio-lifetime" };
            result.cases.Add(videoCheck);
            yield return VideoVerification.Run(videoCheck, fixture);
        }
        CaseResult asynchronous = new() { name = "async-assets-errors-cancellation-lifetime" };
        CaseResult videoReference = new() { name = "video-editor-reference-playback-seek-audio" };
        result.cases.Add(videoReference);
        yield return VideoVerification.Run(videoReference, "red-blue.mp4", true);
        foreach (string fixture in new[] { "red-blue.mp4", "silent.mp4", "mono.mp4" })
        {
            CaseResult detachedVideo = new() { name = "video-unload-false-" + fixture };
            result.cases.Add(detachedVideo);
            yield return VideoVerification.Run(detachedVideo, fixture, false, true);
        }
        CaseResult detachedReference = new() { name = "video-unload-false-editor-reference" };
        result.cases.Add(detachedReference);
        yield return VideoVerification.Run(detachedReference, "red-blue.mp4", true, true);
        result.cases.Add(asynchronous);
        yield return AsyncVerification.Run(asynchronous);
        foreach (bool reference in new[] { true, false })
        {
            CaseResult compute = new() { name = reference ? "compute-editor-reference" : "compute-kernels-buffers-textures-keywords-lifetime" };
            result.cases.Add(compute);
            ComputeVerification.Run(compute, reference);
        }
        CaseResult asynchronousCompute = new() { name = "compute-async-errors-cancellation" };
        result.cases.Add(asynchronousCompute);
        yield return ComputeVerification.RunAsync(asynchronousCompute);
        CaseResult stability = new() { name = "async-snapshots-parallel-cancellation-threading-leaks" };
        result.cases.Add(stability);
        yield return StabilityVerification.Run(stability);
        CaseResult extraBindings = new() { name = "shader-integers-arrays-volume-cube-texture-array" };
        result.cases.Add(extraBindings);
        ShaderVerification.RunMoreBindings(extraBindings);
        foreach (bool reference in new[] { false, true })
        {
            CaseResult shaderLifetime = new() { name = reference ? "shader-unload-false-editor-reference" : "shader-unload-false-generated" };
            result.cases.Add(shaderLifetime);
            yield return ShaderLifetimeVerification.Run(shaderLifetime, reference);
        }
        foreach (bool asyncCreation in new[] { false, true })
        {
            CaseResult shaderApiLifetime = new() { name = asyncCreation ? "shader-api-async-lifetime" : "shader-api-sync-lifetime" };
            result.cases.Add(shaderApiLifetime);
            yield return ShaderLifetimeVerification.Run(shaderApiLifetime, false, true, asyncCreation);
        }
        string[] shaderLabNames = { "shaderlab-file", "shaderlab-async-source", "shaderlab-async-file", "shaderlab-cg-unity-includes", "shaderlab-editor-reference" };
        for (int mode = 0; mode < shaderLabNames.Length; mode++)
        {
            CaseResult shaderLab = new() { name = shaderLabNames[mode] };
            result.cases.Add(shaderLab);
            yield return ShaderLabVerification.Run(shaderLab, mode);
        }
        yield return FallbackVerification.Run(result);
        WriteResult(result, resultPath);
    }

    private static void WriteResult(RunResult result, string resultPath)
    {
        result.passed = result.cases.All(c => c.passed);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(resultPath)));
        File.WriteAllText(resultPath, JsonUtility.ToJson(result, true));
        Debug.Log("RUNTIME_BUNDLES_RESULT: " + (result.passed ? "PASS" : "FAIL"));
        Application.Quit(result.passed ? 0 : 1);
    }

    private static TextAssetData Text(string address, string name, string text)
    { return new TextAssetData(address, name, Encoding.UTF8.GetBytes(text)); }
    private static string Argument(string name)
    {
        string[] args = Environment.GetCommandLineArgs();
        for (int i = 0; i + 1 < args.Length; i++) if (args[i] == name) return args[i + 1];
        return null;
    }
}
