# Builds the two files a release carries, into release\ (ignored by git):
#   Pour-<version>.zip           the app: Pour.exe, its config, the notes and the font licence
#   Pour-osu-mode-<version>.zip  osu! Mode, the module that Settings > osu! Mode > Download fetches
# Upload both to the v<version> release. The module's name and tag are what Pour asks GitHub for.
param([string]$Out = (Join-Path $PSScriptRoot 'release'))
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Get-Version($csproj) { ([xml](Get-Content $csproj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1 }
$ver = Get-Version "$PSScriptRoot\src\Pour.csproj"
$modVer = Get-Version "$PSScriptRoot\osu\Pour.Osu.csproj"
if ($ver -ne $modVer) { throw "src\Pour.csproj is $ver but osu\Pour.Osu.csproj is ${modVer}: they must match" }

dotnet build "$PSScriptRoot\osu\Pour.Osu.csproj" -c Release -nologo -v q   # builds Pour.exe too
if ($LASTEXITCODE -ne 0) { throw 'build failed' }

function New-Zip($name, $files) {
    $stage = Join-Path ([IO.Path]::GetTempPath()) ("pour-pack-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory $stage | Out-Null
    try {
        foreach ($f in $files.GetEnumerator()) { Copy-Item $f.Value (Join-Path $stage $f.Key) }
        New-Item -ItemType Directory -Force $Out | Out-Null
        $zip = Join-Path $Out $name
        if (Test-Path $zip) { Remove-Item $zip }
        [IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip)
        $z = Get-Item $zip
        "{0}  {1:N0} bytes" -f $z.FullName, $z.Length
    } finally { Remove-Item -Recurse -Force $stage }
}

$bin = "$PSScriptRoot\src\bin\Release\net48"
New-Zip "Pour-$ver.zip" ([ordered]@{
    'Pour.exe' = "$bin\Pour.exe"; 'Pour.exe.config' = "$bin\Pour.exe.config"
    'README.txt' = "$PSScriptRoot\docs\README.txt"; 'FONT-LICENSE.txt' = "$PSScriptRoot\src\fonts\OFL.txt"
})
New-Zip "Pour-osu-mode-$ver.zip" ([ordered]@{
    'Pour.Osu.dll' = "$PSScriptRoot\osu\bin\Release\net48\Pour.Osu.dll"; 'README.txt' = "$PSScriptRoot\osu\README.txt"
})
