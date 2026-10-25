# RuntimeBundles

Create Unity AssetBundles at runtime, including assets without public creation APIs.
Early prototype: only TextAsset generation is implemented so far.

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

## Status

- Generates uncompressed UnityFS bundles entirely in memory.
- Uses AssetsTools.NET 3.0.5 to write new serialized files and bundles.
- Creates fresh SerializedFile, AssetBundle, and TextAsset records.
- Passes 729 format checks and six standalone cases per version.
- Verified on all three default versions with Windows, Mono, and D3D11.
- Uses SerializedFile v22 with embedded type trees. Other versions and platforms
  still need testing.
- Next: VideoClip playback and Shader rendering.

The runtime library is in `src/RuntimeBundles`. The Unity harness is in
`harness/Assets`; the runner creates separate projects and players under
`artifacts/` for each version.
