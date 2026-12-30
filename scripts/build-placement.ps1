param([Parameter(Mandatory = $true)][string]$Model)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$modelFile = Get-Item -LiteralPath $Model
if ((Get-FileHash -LiteralPath $modelFile.FullName -Algorithm SHA256).Hash -ne 'F97CEF538B69E0E194A7924EF482CF2C3EC282C14700EC036704024C09BFA82A') {
    throw 'Expected the original placement-v0.2.0.genrs from AlphaArk v0.3.1.'
}
$target = Join-Path $root 'out/placement-cargo'
$assets = Join-Path $root 'out/placement-local'
cargo build --release --offline --locked --manifest-path (Join-Path $root 'src/PlacementNative/Cargo.toml') --target-dir $target
if ($LASTEXITCODE) { throw 'Native placement build failed.' }
New-Item -ItemType Directory -Force -Path $assets | Out-Null
Copy-Item -LiteralPath (Join-Path $target 'release/sa_placement.dll') -Destination $assets -Force
Copy-Item -LiteralPath $modelFile.FullName -Destination (Join-Path $assets 'placement-v0.2.0.genrs') -Force
@"
AlphaArk by Archettto and contributors, v0.3.1
https://github.com/Archettto/alpha-ark/releases/tag/v0.3.1
placement-v0.2.0.genrs (unmodified), CC BY-NC 4.0
https://creativecommons.org/licenses/by-nc/4.0/
Personal, non-commercial use only. No warranty.
Adapted CPU inference source: GPL-3.0-or-later, see NOTICE and LICENSE.
https://github.com/Archettto/alpha-ark/blob/v0.3.1/NOTICE.md
"@ | Set-Content -LiteralPath (Join-Path $assets 'NOTICE.txt') -Encoding UTF8
dotnet build (Join-Path $root 'src/StrongholdAssistant.Host') -c Release -p:WithPlacementModel=true -o (Join-Path $root 'out/placement-app')
if ($LASTEXITCODE) { throw 'Assistant build failed.' }
Copy-Item -LiteralPath (Join-Path $root 'NOTICE'),(Join-Path $root 'LICENSE') -Destination (Join-Path $root 'out/placement-app') -Force
