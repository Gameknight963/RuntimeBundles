# RuntimeBundles

Create Unity AssetBundles at runtime, allowing runtime creation of assets without public creation APIs.
Supports TextAsset generation and runtime VideoClip and Shader creation.

## Usage

Intended mainly for use with Unity mods, although it should work with an Editor project in theory.

- Windows only. If you're interested in using on Linux, open an issue
- Ship `RuntimeBundles.dll` and `AssetsTools.NET.dll` with the mod.

## VideoClip

```csharp
VideoClip clip = VideoClips.Create(mp4Bytes, "intro");
player.clip = clip;
player.Play();

// When finished:
player.Stop();
player.clip = null;
VideoClips.Release(clip);
```

- Call creation and release on Unity's main thread.
- The backing bundle stays loaded until release; release destroys the clip.
- Current input support: non-fragmented H.264 MP4, with optional AAC-LC audio.

## Shader

```csharp
Shader shader = Shaders.Create(hlsl, "effect");
Material material = new(shader);
```

- Windows/D3D11, one unlit pass, with culling and depth writes disabled.
- Accepts HLSL with `Vert` and `Frag` entry points.
- Vertex input is floating-point `POSITION0`. The vertex function produces clip-space positions.
- Uniforms, textures, other bound resources, and ShaderLab input are not supported yet.
- Compilation errors throw `ShaderCompilationException` with the compiler diagnostics.
- Create and release on Unity's main thread. Destroy materials before `Shaders.Release(shader)`.
- Shader schemas are embedded type definitions; GPU programs are compiled from the supplied HLSL.

## Run

```powershell
# Check generated files with AssetsTools.NET; no Unity license needed
dotnet run --project tests/FormatChecks

# Build and run standalone Unity test players
.\tools\verify.ps1

# Test one version
.\tools\verify.ps1 -Versions 2022.3.62f3
```

- Default versions: 2021.3.35f1, 2022.3.62f3, 6000.3.4f1.
- Requires activated Unity Editors with Windows build support for player tests.
- Results and logs: `artifacts/`.
- `-SkipBuild` reruns existing players; rebuild after changing source.
- `-UnityRoot` overrides the Editor installation directory.
