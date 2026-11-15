# Run with PowerShell 7 from an isolated Launcher source copy, with its fixed sibling dependency.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [Parameter(Mandatory)][string]$DependencyArchive,
    [Parameter(Mandatory)][string]$NoticesDirectory
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$source = Split-Path -Parent $PSScriptRoot
$shell = Join-Path (Split-Path -Parent $source) 'windows-shell-core-public-candidate'
$fixed = 'f6ab27ac758338c5a6d33fed81a623df6f723dca'
if ((Test-Path -LiteralPath (Join-Path $source '.git')) -or (Test-Path -LiteralPath (Join-Path $shell '.git'))) {
    throw 'Use isolated source copies, not a Git working tree.'
}
# Compare source files to a fixed Git archive previously made from the companion repository.
$dependencyHash = (Get-FileHash -LiteralPath $DependencyArchive).Hash
if ($dependencyHash -cne 'B858F3D68B029112E6B67E4966FE4715D42F0517B393B05A56B581B786561E50') {
    throw "Expected a git archive --format=zip of fixed ShellInterop $fixed."
}
Add-Type -AssemblyName System.IO.Compression
$depZip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $DependencyArchive).Path)
try {
    $expected = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in $depZip.Entries) {
        if (!$entry.Name) { continue }
        $null = $expected.Add($entry.FullName)
        $stream = $entry.Open()
        try { $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
        finally { $stream.Dispose() }
        if ((Get-FileHash -LiteralPath (Join-Path $shell $entry.FullName)).Hash -cne $hash) {
            throw "Fixed ShellInterop differs: $($entry.FullName)"
        }
    }
    foreach ($item in Get-ChildItem (Join-Path $shell 'src') -File -Force -Recurse) {
        $rel = [IO.Path]::GetRelativePath($shell, $item.FullName).Replace('\','/')
        if ($rel -notmatch '(^|/)(bin|obj)/' -and !$expected.Contains($rel)) {
            throw "Unexpected ShellInterop source input: $rel"
        }
    }
}
finally { $depZip.Dispose() }

$out = [IO.Path]::GetFullPath($OutputDirectory)
foreach ($inputDirectory in $source,$shell) {
    if ([IO.Path]::GetRelativePath($inputDirectory,$out) -notmatch '^\.\.([\\/]|$)' -and
        [IO.Path]::GetPathRoot($inputDirectory) -eq [IO.Path]::GetPathRoot($out)) {
        throw 'Output directory must be outside both source copies.'
    }
}
if (Test-Path -LiteralPath $out) { throw 'Output directory must be new.' }
$null = New-Item -ItemType Directory -Path $out
foreach ($p in 'app','setup','licenses') { $null = New-Item -ItemType Directory -Path (Join-Path $out $p) }
function Publish($project, $target, $extra) {
    & dotnet publish (Join-Path $source $project) -c Release -r win-x64 --self-contained false -p:PlatformTarget=x64 -o (Join-Path $out $target) --nologo @extra
    if ($LASTEXITCODE) { throw "Publish failed: $target" }
}
Publish 'src/Launcher.Avalonia/Launcher.Avalonia.csproj' 'app' @('-p:LauncherShellMode=General')
Publish 'src/Launcher.Avalonia.Setup/Launcher.Avalonia.Setup.csproj' 'setup' @()

$deps = Get-Content -LiteralPath (Join-Path $out 'app/Launcher.Avalonia.deps.json') -Raw | ConvertFrom-Json -AsHashtable
$assets = Get-Content -LiteralPath (Join-Path $source 'src/Launcher.Avalonia/obj/General/project.assets.json') -Raw | ConvertFrom-Json -AsHashtable
$licenseDir = Join-Path $out 'licenses'
$originalNotices = @{
    'Avalonia-MIT.txt' = '213814D306090074D234D760239FF0F67EB9B8D20EEFB4D5631BB39DBE0B769B'
    'MicroCom-MIT.txt' = '6EE769C9AC4DAC9ABB16B98B1341E9528FF9F4AB685481410D3376D14148F3A9'
    'Tmds-DBus-MIT.txt' = 'ACA3B49277ABCC7886CCB2F115603A9F5B15FC3F96019A10C00F2974098B210C'
}
foreach ($name in $originalNotices.Keys) {
    $p = Join-Path $NoticesDirectory $name
    if ((Get-FileHash -LiteralPath $p).Hash -cne $originalNotices[$name]) { throw "Notice differs: $name" }
    Copy-Item -LiteralPath $p -Destination $licenseDir
}
Copy-Item -LiteralPath (Join-Path $shell 'LICENSE') -Destination (Join-Path $licenseDir 'ShellInterop-MIT.txt')
$noticeLines = @(
    'Private validation candidate. Launcher external redistribution terms have not been established.',
    "ShellInterop $fixed : ShellInterop-MIT.txt",
    ''
)
foreach ($name in $deps.libraries.Keys | Sort-Object) {
    $meta = $deps.libraries[$name]
    if ($meta.type -cne 'package') { continue }
    $package = $assets.packageFolders.Keys | ForEach-Object { Join-Path $_ $meta.path } |
        Where-Object { Test-Path -LiteralPath $_ -PathType Container } | Select-Object -First 1
    if (!$package) { throw "Package cache missing: $name" }
    $notices = @(Get-ChildItem -LiteralPath $package -File | Where-Object Name -Match '^(LICENSE|THIRD.PARTY.NOTICES)(\.txt)?$')
    $names = @()
    foreach ($notice in $notices) {
        $file = $name.Replace('/','-') + '-' + $notice.Name
        if (!$file.EndsWith('.txt', [StringComparison]::OrdinalIgnoreCase)) { $file += '.txt' }
        Copy-Item -LiteralPath $notice.FullName -Destination (Join-Path $licenseDir $file)
        $names += $file
    }
    if ($names.Count -eq 0) {
        if ($name -match '^Avalonia(\.[a-z0-9.]+)?/12\.1\.4$') { $names = @('Avalonia-MIT.txt') }
        elseif ($name -ceq 'MicroCom.Runtime/0.11.6') { $names = @('MicroCom-MIT.txt') }
        elseif ($name -ceq 'Tmds.DBus.Protocol/0.94.1') { $names = @('Tmds-DBus-MIT.txt') }
        else { throw "No license mapping: $name" }
    }
    $noticeLines += "$name : $($names -join ', ')"
}
$noticeLines | Set-Content -Encoding utf8NoBOM (Join-Path $licenseDir 'THIRD-PARTY-NOTICES.txt')

$expectedApp = @('Launcher.Avalonia.exe','Launcher.Avalonia.deps.json','Launcher.Avalonia.runtimeconfig.json','ShellInterop.JumpList.xml')
foreach ($target in $deps.targets[$deps.runtimeTarget.name].Values) {
    foreach ($type in 'runtime','native','resources') {
        if ($null -ne $target[$type]) { $expectedApp += $target[$type].Keys | ForEach-Object { Split-Path -Leaf $_ } }
    }
}
$expectedSetup = @('Launcher.Avalonia.Setup.exe','Launcher.Avalonia.Setup.dll','Launcher.Avalonia.Setup.deps.json','Launcher.Avalonia.Setup.runtimeconfig.json')
$manifest = [ordered]@{}
$files = [ordered]@{}
foreach ($folder in 'app','setup','licenses') {
    foreach ($item in Get-ChildItem -LiteralPath (Join-Path $out $folder) -Force | Sort-Object Name) {
        $valid = switch ($folder) {
            'app' { $item.Name -cin $expectedApp }
            'setup' { $item.Name -cin $expectedSetup }
            'licenses' { $item.Name -match '^[a-zA-Z0-9_.-]+\.txt$' }
        }
        if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or !$valid) {
            throw "Unexpected package entry: $folder/$($item.Name)"
        }
        if ($folder -ceq 'app') { $manifest.Add($item.Name, (Get-FileHash -LiteralPath $item.FullName).Hash) }
        $files.Add("$folder/$($item.Name)", $item.FullName)
    }
}
if (@($expectedApp | Where-Object { !$manifest.Contains($_) }).Count -or
    @($expectedSetup | Where-Object { !$files.Contains("setup/$_") }).Count) {
    throw 'Publish does not contain every expected file.'
}
$manifestFile = Join-Path $out 'app-manifest.json'
$manifest | ConvertTo-Json | Set-Content -LiteralPath $manifestFile -Encoding utf8NoBOM
$files.Add('app-manifest.json', $manifestFile)
$files.Add('SETUP.txt', (Join-Path $source 'src/Launcher.Avalonia.Setup/SETUP.txt'))

$packagePath = Join-Path $out 'JumpListLauncher.Avalonia.General-win-x64.zip'
$zip = [IO.Compression.ZipFile]::Open($packagePath, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($key in $files.Keys) {
        $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $files[$key], $key, 'Optimal')
    }
}
finally { $zip.Dispose() }
$zip = [IO.Compression.ZipFile]::OpenRead($packagePath)
try {
    if ($zip.Entries.Count -ne $files.Count) { throw 'ZIP entry count mismatch.' }
    foreach ($entry in $zip.Entries) {
        $stream = $entry.Open()
        try { $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
        finally { $stream.Dispose() }
        if ($hash -cne (Get-FileHash -LiteralPath $files[$entry.FullName]).Hash) { throw "ZIP entry mismatch: $($entry.FullName)" }
    }
}
finally { $zip.Dispose() }
Get-FileHash -LiteralPath $packagePath
