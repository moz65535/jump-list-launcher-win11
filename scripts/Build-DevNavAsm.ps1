param(
    [ValidateSet('Debug','Release')][string]$Configuration='Debug',
    [ValidatePattern('^[a-fA-F0-9]{32}$')][string]$TestScope
)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$vswhere=Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs=& $vswhere -latest -version '[18.0,19.0)' -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if($LASTEXITCODE -ne 0 -or !$vs){throw 'VS2026 MASM toolset required'}
$version=Get-ChildItem -LiteralPath (Join-Path (@($vs)[0]) 'VC\Tools\MSVC') -Directory|Sort-Object {[version]$_.Name} -Descending|Select-Object -First 1
$tools=Join-Path $version.FullName 'bin\Hostx64\x64'
$kits=Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10'
$sdk=Get-ChildItem -LiteralPath (Join-Path $kits 'Lib') -Directory|Where-Object {Test-Path -LiteralPath (Join-Path $_.FullName 'um\x64\user32.lib')}|Sort-Object {[version]$_.Name} -Descending|Select-Object -First 1
foreach($file in @('ml64.exe','link.exe')){if(!(Test-Path -LiteralPath (Join-Path $tools $file))){throw ('Missing '+$file)}}
if(!$sdk){throw 'Windows SDK required'}
$class='JumpListLauncher.Win11.Dev.AsmNavigation.v1'
$out=Join-Path $root "artifacts\native\Dev\x64\$Configuration"
$obj=Join-Path $root "artifacts\obj\Dev\JumpNavAsm\$Configuration"
if($TestScope){
    $TestScope=$TestScope.ToLowerInvariant();$class+='.test-'+$TestScope
    $out=Join-Path $root "artifacts\navigation-tests\$TestScope\bin"
    $obj=Join-Path $root "artifacts\navigation-tests\$TestScope\obj"
}
$null=New-Item -ItemType Directory -Force -Path $out,$obj
$words=@($class.ToCharArray()|ForEach-Object {[string][int]$_})+@('0')
$declarations=@()
for($i=0;$i -lt $words.Count;$i+=16){
    $prefix=if($i -eq 0){'WindowClass dw '}else{' dw '}
    $declarations+=$prefix+($words[$i..([Math]::Min($i+15,$words.Count-1))] -join ',')
}
[IO.File]::WriteAllText((Join-Path $obj 'NavWindowClass.g.inc'),($declarations -join [Environment]::NewLine),[Text.UTF8Encoding]::new($false))
$savedPath=$env:PATH
try {
    $env:PATH=(Join-Path $kits "bin\$($sdk.Name)\x64")+';'+$savedPath
    & (Join-Path $tools 'ml64.exe') /nologo /c "/I$obj" "/Fo$obj\JumpNavAsm.obj" (Join-Path $root 'src\JumpNavAsm\JumpNavAsm.asm')
    if($LASTEXITCODE -ne 0){throw 'MASM build failed'}
    & (Join-Path $tools 'link.exe') @('/NOLOGO','/ENTRY:EntryPoint','/SUBSYSTEM:WINDOWS','/MACHINE:X64','/NODEFAULTLIB','/DYNAMICBASE','/HIGHENTROPYVA','/NXCOMPAT','/FIXED:NO','/INCREMENTAL:NO','/MANIFEST:EMBED',"/MANIFESTUAC:level='asInvoker' uiAccess='false'",("/LIBPATH:"+(Join-Path $sdk.FullName 'um\x64')),"/OUT:$out\JumpNavAsm.exe",(Join-Path $obj 'JumpNavAsm.obj'),'kernel32.lib','user32.lib')
    if($LASTEXITCODE -ne 0){throw 'MASM link failed'}
}finally{$env:PATH=$savedPath}
Write-Output (Join-Path $out 'JumpNavAsm.exe')
