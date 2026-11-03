param([ValidateSet('Stable', 'Dev')][string]$LauncherChannel = 'Dev')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
& (Join-Path $PSScriptRoot 'Build-Native.ps1') -Configuration Release -LauncherChannel $LauncherChannel
Push-Location $root
try {
    & dotnet publish src/Launcher/Launcher.csproj -c Release -r win-x64 --self-contained true "/p:LauncherChannel=$LauncherChannel" /p:SkipNativeBuild=true /p:PublishSingleFile=false /p:PublishTrimmed=false --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
    $output = Join-Path $root "artifacts\$LauncherChannel\Release\publish"
    $stem = if ($LauncherChannel -ceq 'Stable') { 'JumpListLauncher' } else { 'JumpListLauncher.Dev' }
    $info = & (Join-Path $PSScriptRoot 'Get-LauncherChannelInfo.ps1') (Join-Path $output "$stem.exe")
    if ($info.Channel -cne $LauncherChannel) { throw 'Published channel mismatch.' }
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    $vs = & $vswhere -latest -version '[18.0,19.0)' -products '*' -property installationPath
    $redist = Get-ChildItem (Join-Path $vs 'VC\Redist\MSVC') -Directory | Where-Object Name -Match '^\d' | Sort-Object Name -Descending | Select-Object -First 1
    $crt = Get-ChildItem (Join-Path $redist.FullName 'x64') -Directory -Filter '*.CRT' | Select-Object -First 1
    if (!$crt) { throw 'Redistributable x64 CRT not found.' }
    Copy-Item (Join-Path $crt.FullName '*.dll') -Destination $output -Force
    $licenses = Join-Path $output 'licenses'
    New-Item -ItemType Directory -Force $licenses | Out-Null
    $runtime = Get-Content (Join-Path $output "$stem.runtimeconfig.json") -Raw | ConvertFrom-Json
    $assets = Get-Content (Join-Path $root "artifacts\obj\$LauncherChannel\Launcher\project.assets.json") -Raw | ConvertFrom-Json
    $cache = @($assets.packageFolders.PSObject.Properties.Name)[0]
    foreach ($framework in $runtime.runtimeOptions.includedFrameworks) {
        $package = ($framework.name + '.Runtime.win-x64').ToLowerInvariant()
        $packageRoot = Join-Path $cache "$package\$($framework.version)"
        $destination = Join-Path $licenses "$package-$($framework.version)"
        New-Item -ItemType Directory -Force $destination | Out-Null
        Get-ChildItem -LiteralPath $packageRoot -File | Where-Object Name -Match 'LICENSE|NOTICE' | Copy-Item -Destination $destination -Force
    }
    foreach ($notice in @('Redist.txt', 'ThirdPartyNotices.txt')) {
        $source = Get-ChildItem (Join-Path $vs 'Licenses') -Filter $notice -File -Recurse | Select-Object -First 1
        if (!$source) { throw "Visual Studio notice missing: $notice" }
        Copy-Item -LiteralPath $source.FullName -Destination (Join-Path $licenses "VisualStudio-$notice") -Force
    }
    [IO.File]::WriteAllText((Join-Path $licenses 'README.txt'), 'Includes .NET/WindowsDesktop runtime notices and app-local MSVC x64 Release CRT. Redistribution terms: https://learn.microsoft.com/visualstudio/productinfo/redistribution-vs')
    Write-Output "Published $LauncherChannel : $output"
} finally { Pop-Location }
