param(
    [string]$Version = '11.0.0',
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'dist'),
    [switch]$Package
)

$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^(0|[1-9]\d{0,4})\.(0|[1-9]\d{0,4})\.(0|[1-9]\d{0,4})$' -or
    ($Version.Split('.') | Where-Object { [int]$_ -gt 65534 })) {
    throw "Expected a three-part Windows version, such as 10.0.0"
}

$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
$metadata = Join-Path $env:WINDIR 'System32\WinMetadata'
$source = Join-Path $PSScriptRoot 'source'
$references = @(
    'System.Windows.Forms.dll', 'System.Drawing.dll', 'System.Runtime.Serialization.dll',
    'System.Web.Extensions.dll', 'System.Security.dll', 'System.IO.Compression.dll',
    (Join-Path $framework 'System.Runtime.dll'),
    (Join-Path $metadata 'Windows.Foundation.winmd'),
    (Join-Path $metadata 'Windows.Storage.winmd'),
    (Join-Path $metadata 'Windows.Media.winmd')
) | ForEach-Object { "/reference:$_" }
$files = @(Get-ChildItem -LiteralPath $source -Filter '*.cs' | ForEach-Object FullName)
$output = (New-Item -ItemType Directory -Path $OutputDirectory -Force).FullName
$toolsOutput = Join-Path $output 'tools'
$work = Join-Path $output ('build-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work,$toolsOutput -Force | Out-Null
try {
    $assemblyInfo = Join-Path $work 'AssemblyInfo.cs'
    @"
using System.Reflection;
[assembly: AssemblyTitle("AKP05E Pro")]
[assembly: AssemblyProduct("AKP05E Pro")]
[assembly: AssemblyVersion("$Version.0")]
[assembly: AssemblyFileVersion("$Version.0")]
"@ | Set-Content -LiteralPath $assemblyInfo -Encoding ascii
    $common = @('/nologo','/platform:x64','/optimize+','/warnaserror+','/codepage:65001')
    $gui = Join-Path $output 'AKP05E-Pro.exe'
    $cli = Join-Path $toolsOutput 'akp05e.exe'
    & $compiler @common /target:winexe /main:Configurator @references "/win32icon:$source\app.ico" "/out:$gui" $assemblyInfo @files
    if ($LASTEXITCODE -ne 0) { throw "GUI compilation failed ($LASTEXITCODE)" }
    & $compiler @common /target:exe /main:Program @references "/out:$cli" $assemblyInfo @files
    if ($LASTEXITCODE -ne 0) { throw "CLI compilation failed ($LASTEXITCODE)" }
    if ($Package) {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'tools\bindings.demo.txt'),(Join-Path $PSScriptRoot 'tools\sample-key.jpg') -Destination $toolsOutput
        $zip = Join-Path $output 'akp05e-pro-windows-x64.zip'
        $items = @($gui,$toolsOutput,(Join-Path $PSScriptRoot 'README.md'),(Join-Path $PSScriptRoot 'bindings.example.txt'),(Join-Path $PSScriptRoot 'icons'))
        Compress-Archive -LiteralPath $items -DestinationPath $zip -Force
        Write-Output $zip
    }
}
finally {
    Remove-Item -LiteralPath $assemblyInfo -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $work -ErrorAction SilentlyContinue
}
