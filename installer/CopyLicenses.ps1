param([Parameter(Mandatory)][string]$Publish, [Parameter(Mandatory)][string]$Version)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
foreach ($name in @('LICENSE','LICENSE.upstream','NOTICE','ASSETS.md')) {
    Copy-Item -LiteralPath (Join-Path $root $name) -Destination $Publish
}

# 安装器和更新器都按 app 目录整体处理附加声明，保持发行包的根目录结构不变。
$licenses = Join-Path $Publish 'app/licenses'
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'licenses') -Destination $licenses -Recurse
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'LICENSE.InnoSetup.txt') -Destination $licenses
Copy-Item -LiteralPath (Join-Path $root 'src/replay/upstream.json') -Destination (Join-Path $licenses 'arknights-live.json')
$repo = 'https://github.com/LBEILC/StrongholdAssistant'
@"
StrongholdAssistant v$Version
官方发行包的对应源代码与构建脚本可按相同版本标签免费下载。
$repo/archive/refs/tags/v$Version.zip
$repo/tree/v$Version

从该标签构建请参阅 README.md、scripts/package.ps1 和 installer/。
第三方库的来源和许可见本目录的 README.md。历史版本以各自标签的许可为准。
本地构建和其他分发者的修改版请向构建者索取实际使用的源代码。
"@ | Set-Content -LiteralPath (Join-Path $licenses 'SOURCE.txt') -Encoding UTF8

# 直接取实际还原的包内原文。Remix Icon 4.9.1 的 package.json 与随包 License 不一致。
$ui = Join-Path $root 'src/ui/node_modules'
Copy-Item -LiteralPath (Join-Path $ui 'svelte/LICENSE.md') -Destination (Join-Path $licenses 'svelte.txt')
Copy-Item -LiteralPath (Join-Path $ui 'clsx/license') -Destination (Join-Path $licenses 'clsx.txt')
Copy-Item -LiteralPath (Join-Path $ui 'remixicon/License') -Destination (Join-Path $licenses 'RemixIcon.txt')

# 自包含发布的运行库版本由 SDK 选择，以宿主实际发布清单为准。
$assets = Get-Content -LiteralPath (Join-Path $root 'src/StrongholdAssistant.Host/obj/project.assets.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$deps = Get-Content -LiteralPath (Join-Path $Publish 'app/StrongholdAssistant.deps.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$packages = $deps.libraries.PSObject.Properties.Name -replace '^runtimepack\.', ''
$notices = @{
    'Microsoft.NETCore.App.Runtime.win-x64' = 'LICENSE.TXT','THIRD-PARTY-NOTICES.TXT'
    'Microsoft.WindowsDesktop.App.Runtime.win-x64' = 'LICENSE'
    'CommunityToolkit.Mvvm' = 'License.md','ThirdPartyNotices.txt'
    'Microsoft.ML.OnnxRuntime' = 'LICENSE','ThirdPartyNotices.txt'
    'Microsoft.Web.WebView2' = 'LICENSE.txt','NOTICE.txt'
    'System.Numerics.Tensors' = 'LICENSE.TXT','THIRD-PARTY-NOTICES.TXT'
}
foreach ($name in $notices.Keys) {
    [string]$package = $packages -like "$name/*"
    if (!$package) { throw "发布清单中缺少 $name，请核对第三方许可。" }
    $source = Join-Path $assets.project.restore.packagesPath $package
    $target = New-Item -ItemType Directory -Path (Join-Path $licenses $name)
    foreach ($file in $notices[$name]) {
        Copy-Item -LiteralPath (Join-Path $source $file) -Destination $target.FullName
    }
}
