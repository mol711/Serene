[CmdletBinding()]
param(
    [string]$OutputPath
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Publish-SereneFilter.ps1')
$distributionRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if (-not $OutputPath) {
    $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
    $OutputPath = Join-Path $distributionRoot "artifacts/Serene-Unity-$stamp.zip"
}
$OutputPath = [IO.Path]::GetFullPath($OutputPath)
if (Test-Path -LiteralPath $OutputPath) { throw "Output already exists: $OutputPath" }

# Include only portable project inputs. Never traverse Library, UserSettings,
# local builds, the desktop app, or arbitrary files added to the distribution root.
$directories = @('unity/Assets', 'unity/Packages', 'unity/ProjectSettings', 'licenses', 'tools', 'docs')
$rootFiles = @('Open-Unity.cmd', 'START_HERE.md', 'LICENSE', 'NOTICE', '.gitignore', '.gitattributes')
$files = [Collections.Generic.List[IO.FileInfo]]::new()
foreach ($relative in $directories) {
    $directory = Join-Path $distributionRoot $relative
    if (-not (Test-Path -LiteralPath $directory -PathType Container)) { throw "Missing: $relative" }
    $pending = [Collections.Generic.Stack[string]]::new()
    $pending.Push($directory)
    while ($pending.Count -gt 0) {
        foreach ($entry in Get-ChildItem -LiteralPath $pending.Pop() -Force) {
            if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Cannot share linked path: $($entry.FullName)" }
            if ($entry.PSIsContainer) {
                if ((Test-SereneExcludedDirectoryName -Name $entry.Name) -or
                    ($entry.Name -in @('node_modules', 'bin', 'obj', '__pycache__'))) { continue }
                $pending.Push($entry.FullName)
            } elseif (-not (Test-SereneExcludedFileName -Name $entry.Name) -and $entry.Extension -ne '.pyc') {
                $files.Add($entry)
            }
        }
    }
}
foreach ($relative in $rootFiles) { $files.Add((Get-Item -LiteralPath (Join-Path $distributionRoot $relative))) }
# Keep this package focused on Unity; the full distribution README also describes WPF.
$quickStart = Get-Item -LiteralPath (Join-Path $distributionRoot 'START_HERE.md')

foreach ($required in @('unity/Assets/Scenes/Phase0Renderer.unity', 'unity/Packages/manifest.json',
    'unity/Packages/packages-lock.json', 'unity/ProjectSettings/ProjectVersion.txt')) {
    if (-not (Test-Path -LiteralPath (Join-Path $distributionRoot $required) -PathType Leaf)) { throw "Missing: $required" }
}
foreach ($file in $files) {
    if ($file.FullName -notmatch '[\\/]unity[\\/]Assets[\\/]' -or $file.Extension -eq '.meta') { continue }
    if (-not (Test-Path -LiteralPath ($file.FullName + '.meta'))) { throw "Missing asset metadata: $($file.FullName)" }
}

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($OutputPath)) | Out-Null
$tempOutput = "$OutputPath.tmp"
if (Test-Path -LiteralPath $tempOutput) { Remove-Item -LiteralPath $tempOutput -Force }
try {
    $archive = [IO.Compression.ZipFile]::Open($tempOutput, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in ($files | Sort-Object FullName)) {
            $relative = $file.FullName.Substring($distributionRoot.Length + 1).Replace('\', '/')
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName,
                "Serene/$relative", [IO.Compression.CompressionLevel]::Optimal) | Out-Null
        }
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $quickStart.FullName,
            'Serene/README.md', [IO.Compression.CompressionLevel]::Optimal) | Out-Null
    } finally { $archive.Dispose() }
    Move-Item -LiteralPath $tempOutput -Destination $OutputPath
} catch {
    Remove-Item -LiteralPath $tempOutput -Force -ErrorAction SilentlyContinue
    throw
}
$hash = (Get-FileHash -LiteralPath $OutputPath -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText(($OutputPath + '.sha256'), "$hash  $([IO.Path]::GetFileName($OutputPath))`n", [Text.UTF8Encoding]::new($false))
Write-Output "UNITY_SHARE_OK: $OutputPath"
Write-Output "Files: $($files.Count + 1); SHA256: $hash"
