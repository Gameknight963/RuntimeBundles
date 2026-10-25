$ErrorActionPreference = 'Stop'
$fixtures = Join-Path (Split-Path -Parent $PSScriptRoot) 'tests\FormatChecks\Fixtures'
New-Item -ItemType Directory -Force -Path $fixtures | Out-Null
& ffmpeg -hide_banner -loglevel error -f lavfi -i 'color=c=red:s=64x48:r=30:d=1' -f lavfi -i 'color=c=blue:s=64x48:r=30:d=1' -f lavfi -i 'sine=frequency=440:sample_rate=48000:duration=2' -filter_complex '[0:v][1:v]concat=n=2:v=1:a=0[v]' -map '[v]' -map 2:a -c:v libx264 -pix_fmt yuv420p -g 15 -c:a aac -ac 2 -movflags +faststart -y "$fixtures\red-blue.mp4"
if ($LASTEXITCODE -ne 0) { throw 'Red/blue fixture generation failed.' }
& ffmpeg -hide_banner -loglevel error -f lavfi -i 'color=c=green:s=96x64:r=24000/1001:d=1.001' -c:v libx264 -pix_fmt yuv420p -an -y "$fixtures\silent.mp4"
if ($LASTEXITCODE -ne 0) { throw 'Silent fixture generation failed.' }
& ffmpeg -hide_banner -loglevel error -i "$fixtures\red-blue.mp4" -c:v copy -c:a aac -ar 44100 -ac 1 -y "$fixtures\mono.mp4"
if ($LASTEXITCODE -ne 0) { throw 'Mono fixture generation failed.' }
