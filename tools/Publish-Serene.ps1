[CmdletBinding()]
param(
    [string]$RendererPath,
    [string]$OutputDirectory,
    [string]$Version,
    [switch]$SkipRenderer
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Publish-SereneFilter.ps1')

function Get-RepoRelativePath {
    param(
        [Parameter(Mandatory = $true)][string]$BasePath,
        [Parameter(Mandatory = $true)][string]$TargetPath
    )

    $baseFull = [IO.Path]::GetFullPath($BasePath).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    $targetFull = [IO.Path]::GetFullPath($TargetPath)
    if ($targetFull.StartsWith($baseFull, [StringComparison]::OrdinalIgnoreCase)) {
        return $targetFull.Substring($baseFull.Length).Replace('\', '/')
    }
    return [IO.Path]::GetFileName($targetFull)
}

function Copy-FilteredTree {
    param(
        [Parameter(Mandatory = $true)][string]$SourceRoot,
        [Parameter(Mandatory = $true)][string]$DestRoot
    )

    $sourceFull = [IO.Path]::GetFullPath($SourceRoot).TrimEnd('\', '/')
    $destFull = [IO.Path]::GetFullPath($DestRoot)
    [IO.Directory]::CreateDirectory($destFull) | Out-Null

    $pending = [Collections.Generic.Stack[string]]::new()
    $pending.Push($sourceFull)
    while ($pending.Count -gt 0) {
        $currentDir = $pending.Pop()
        foreach ($entry in Get-ChildItem -LiteralPath $currentDir -Force) {
            if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw "Cannot package linked path: $($entry.Name)"
            }
            $relative = $entry.FullName.Substring($sourceFull.Length + 1)
            if ($entry.PSIsContainer) {
                if (Test-SereneExcludedRelativePath -RelativePath $relative -IsDirectory $true) { continue }
                $pending.Push($entry.FullName)
            } else {
                if (Test-SereneExcludedRelativePath -RelativePath $relative -IsDirectory $false) { continue }
                $targetPath = Join-Path $destFull $relative
                if (Test-Path -LiteralPath $targetPath -PathType Leaf) {
                    throw "Destination file already exists: $($relative.Replace('\', '/'))"
                }
                [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($targetPath)) | Out-Null
                [IO.File]::Copy($entry.FullName, $targetPath, $false)
            }
        }
    }
}

function Format-ExtensionSummary {
    param(
        [Parameter(Mandatory = $true)][IO.FileInfo[]]$Files
    )

    $groups = $Files | Group-Object {
        if ([string]::IsNullOrEmpty($_.Extension)) { '(no-ext)' } else { $_.Extension.ToLowerInvariant() }
    } | Sort-Object Count -Descending
    return (($groups | ForEach-Object { "$($_.Name):$($_.Count)" }) -join ', ')
}

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$artifactsRoot = Join-Path $repoRoot 'artifacts'

if (-not $OutputDirectory) {
    if ($Version) {
        if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Version must look like 1.0.0: $Version" }
        $OutputDirectory = Join-Path $artifactsRoot "Serene-v$Version-win-x64"
    } else {
        $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
        $OutputDirectory = Join-Path $artifactsRoot "Serene-$stamp"
    }
}
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory).TrimEnd('\', '/')
$zipPath = "$OutputDirectory.zip"
$shaPath = "$zipPath.sha256"

if (Test-Path -LiteralPath $OutputDirectory) {
    throw "Output directory already exists: $(Get-RepoRelativePath -BasePath $repoRoot -TargetPath $OutputDirectory)"
}
if (Test-Path -LiteralPath $zipPath) {
    throw "Output archive already exists: $(Get-RepoRelativePath -BasePath $repoRoot -TargetPath $zipPath)"
}
if (Test-Path -LiteralPath $shaPath) {
    throw "Output checksum already exists: $(Get-RepoRelativePath -BasePath $repoRoot -TargetPath $shaPath)"
}

$appProject = Join-Path $repoRoot 'desktop/Serene.App/Serene.App.csproj'
$agentProject = Join-Path $repoRoot 'desktop/Serene.Agent/Serene.Agent.csproj'
$taskGateProject = Join-Path $repoRoot 'desktop/Serene.TaskGate/Serene.TaskGate.csproj'
$quickStartSource = Join-Path $repoRoot 'tools/distribution-quickstart.txt'
$licenseFile = Join-Path $repoRoot 'LICENSE'
$noticeFile = Join-Path $repoRoot 'NOTICE'
$licensesDir = Join-Path $repoRoot 'licenses'

foreach ($requiredLeaf in @($appProject, $agentProject, $taskGateProject, $quickStartSource, $licenseFile, $noticeFile)) {
    if (-not (Test-Path -LiteralPath $requiredLeaf -PathType Leaf)) {
        throw "Missing required file: $(Get-RepoRelativePath -BasePath $repoRoot -TargetPath $requiredLeaf)"
    }
}
if (-not (Test-Path -LiteralPath $licensesDir -PathType Container)) {
    throw 'Missing required directory: licenses'
}
if ($Version) {
    # The archive name, the Windows programs and the Unity player must carry the same version.
    $desktopVersion = ([xml][IO.File]::ReadAllText((Join-Path $repoRoot 'desktop/Directory.Build.props'))).Project.PropertyGroup.Version
    if ($desktopVersion -ne $Version) { throw "desktop/Directory.Build.props has version $desktopVersion, not $Version." }
    $unitySettings = [IO.File]::ReadAllText((Join-Path $repoRoot 'unity/ProjectSettings/ProjectSettings.asset'))
    if ($unitySettings -notmatch "(?m)^  bundleVersion: $([regex]::Escape($Version))\s*$") { throw "Unity bundleVersion is not $Version." }
}

if (-not $SkipRenderer) {
    if (-not $RendererPath) {
        $RendererPath = Join-Path $repoRoot 'artifacts/renderer'
    }
    $RendererPath = [IO.Path]::GetFullPath($RendererPath)
    if (-not (Test-Path -LiteralPath $RendererPath -PathType Container)) {
        throw "Missing Unity renderer directory (build via 'Serene > Build Windows Renderer' or pass -RendererPath, or use -SkipRenderer)."
    }
    $rendererExe = Join-Path $RendererPath 'Serene.exe'
    if (-not (Test-Path -LiteralPath $rendererExe -PathType Leaf)) {
        throw "Missing Unity renderer executable 'Serene.exe' in renderer directory (build via 'Serene > Build Windows Renderer' or pass -RendererPath, or use -SkipRenderer)."
    }
}

$outputParent = [IO.Path]::GetDirectoryName($OutputDirectory)
[IO.Directory]::CreateDirectory($outputParent) | Out-Null
# Stage next to the final output directory so Directory.Move / File.Move stay atomic on the same volume.
$stagingRoot = Join-Path $outputParent ('.publish-staging-' + [Guid]::NewGuid().ToString('N'))
$appStage = Join-Path $stagingRoot 'app'
$agentStage = Join-Path $stagingRoot 'agent'
$taskGateStage = Join-Path $stagingRoot 'taskgate'
$stagedOutput = Join-Path $stagingRoot 'output'
$stagedZip = Join-Path $stagingRoot 'package.zip'

try {
    [IO.Directory]::CreateDirectory($appStage) | Out-Null
    [IO.Directory]::CreateDirectory($agentStage) | Out-Null
    [IO.Directory]::CreateDirectory($taskGateStage) | Out-Null
    [IO.Directory]::CreateDirectory($stagedOutput) | Out-Null

    Write-Host 'Publishing Serene.App (Release, win-x64, self-contained)...'
    & dotnet publish $appProject -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -p:SereneExcludeAgentFromPublish=true -p:SereneExcludeTaskGateFromPublish=true -o $appStage
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for Serene.App (exit code $LASTEXITCODE)." }

    Write-Host 'Publishing Serene.Agent (Release, win-x64, self-contained)...'
    & dotnet publish $agentProject -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -o $agentStage
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for Serene.Agent (exit code $LASTEXITCODE)." }

    Write-Host 'Publishing Serene.TaskGate (Release, win-x64, self-contained)...'
    & dotnet publish $taskGateProject -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -o $taskGateStage
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for Serene.TaskGate (exit code $LASTEXITCODE)." }

    # Place Serene.App at root and Serene.Agent in agent\ to keep Microsoft.WindowsDesktop.App
    # and Microsoft.NETCore.App runtimes isolated (avoids WindowsBase.dll collision).
    # Place Serene.TaskGate next to Serene.App.exe (sharing the bundled .NET runtime DLLs in root).
    Copy-FilteredTree -SourceRoot $appStage -DestRoot $stagedOutput
    Copy-FilteredTree -SourceRoot $agentStage -DestRoot (Join-Path $stagedOutput 'agent')
    foreach ($gateFile in @('Serene.TaskGate.exe', 'Serene.TaskGate.dll', 'Serene.TaskGate.deps.json', 'Serene.TaskGate.runtimeconfig.json')) {
        $gateSrc = Join-Path $taskGateStage $gateFile
        if (-not (Test-Path -LiteralPath $gateSrc -PathType Leaf)) {
            throw "Missing expected TaskGate published file: $gateFile"
        }
        [IO.File]::Copy($gateSrc, (Join-Path $stagedOutput $gateFile), $false)
    }

    foreach ($unexpectedRootAgent in @('Serene.Agent.exe', 'Serene.Agent.dll', 'Serene.Agent.deps.json', 'Serene.Agent.runtimeconfig.json')) {
        if (Test-Path -LiteralPath (Join-Path $stagedOutput $unexpectedRootAgent)) {
            throw "Unexpected $unexpectedRootAgent in distribution root; expected under agent\ only."
        }
    }

    $requiredPublishedFiles = @(
        'Serene.App.exe',
        'Serene.App.dll',
        'Serene.App.deps.json',
        'Serene.App.runtimeconfig.json',
        'Serene.TaskGate.exe',
        'Serene.TaskGate.dll',
        'Serene.TaskGate.deps.json',
        'Serene.TaskGate.runtimeconfig.json',
        'agent/Serene.Agent.exe',
        'agent/Serene.Agent.dll',
        'agent/Serene.Agent.deps.json',
        'agent/Serene.Agent.runtimeconfig.json',
        'Strings/Chat.ja.json',
        'Assets/Personas/mogana/persona.json',
        'Assets/Personas/shino/persona.json'
    )
    foreach ($rel in $requiredPublishedFiles) {
        if (-not (Test-Path -LiteralPath (Join-Path $stagedOutput $rel) -PathType Leaf)) {
            throw "Missing expected published file: $rel"
        }
    }

    foreach ($rc in @('Serene.App.runtimeconfig.json', 'Serene.TaskGate.runtimeconfig.json', 'agent/Serene.Agent.runtimeconfig.json')) {
        $rcText = [IO.File]::ReadAllText((Join-Path $stagedOutput $rc), [Text.Encoding]::UTF8)
        if ($rcText -notmatch '"includedFrameworks"') {
            throw "Runtime config is not self-contained (missing includedFrameworks): $rc"
        }
    }

    if (-not $SkipRenderer) {
        $rendererDest = Join-Path $stagedOutput 'renderer'
        Copy-FilteredTree -SourceRoot $RendererPath -DestRoot $rendererDest
        if (-not (Test-Path -LiteralPath (Join-Path $rendererDest 'Serene.exe') -PathType Leaf)) {
            throw 'Missing renderer/Serene.exe after copy.'
        }

        # Unity writes the full path of the .pdb (with the Windows user name) into the managed DLLs it compiles.
        # Blank the path in the copies; it is only a pointer to a debug file that is not shipped.
        $latin1 = [Text.Encoding]::GetEncoding(28591)
        foreach ($dll in Get-ChildItem -LiteralPath (Join-Path $rendererDest 'Serene_Data/Managed') -Filter '*.dll') {
            $text = $latin1.GetString([IO.File]::ReadAllBytes($dll.FullName))
            $clean = [regex]::Replace($text, '(?<=RSDS[\s\S]{20})[A-Za-z]:\\[^\x00]*?\.pdb(?=\x00)', { param($m) [string]::new([char]0, $m.Length) })
            if ($clean.Length -ne $text.Length) { throw "Debug path cleanup changed the size of $($dll.Name)." }
            if (-not [string]::Equals($clean, $text, [StringComparison]::Ordinal)) { [IO.File]::WriteAllBytes($dll.FullName, $latin1.GetBytes($clean)) }
        }
    }

    # Build Japanese filename "hajimeni.txt" using Unicode code points so PowerShell 5.1 stays encoding-safe.
    $quickStartName = ([string]::new([char[]]@(0x306F, 0x3058, 0x3081, 0x306B))) + '.txt'
    [IO.File]::Copy($quickStartSource, (Join-Path $stagedOutput $quickStartName), $false)
    [IO.File]::Copy($licenseFile, (Join-Path $stagedOutput 'LICENSE'), $false)
    [IO.File]::Copy($noticeFile, (Join-Path $stagedOutput 'NOTICE'), $false)
    Copy-FilteredTree -SourceRoot $licensesDir -DestRoot (Join-Path $stagedOutput 'licenses')

    # The app tells the user to run tools\voice\Get-VoiceModels.ps1, so ship that folder (scripts and guide only).
    Copy-FilteredTree -SourceRoot (Join-Path $repoRoot 'tools/voice') -DestRoot (Join-Path $stagedOutput 'tools/voice')

    # License texts of the third-party code inside the published programs. A missing text stops the packaging.
    $nugetRoot = $env:NUGET_PACKAGES
    if (-not $nugetRoot) { $nugetRoot = Join-Path $env:USERPROFILE '.nuget/packages' }
    $appRuntimeConfig = [IO.File]::ReadAllText((Join-Path $stagedOutput 'Serene.App.runtimeconfig.json')) | ConvertFrom-Json
    $runtimeVersion = @{}
    foreach ($framework in $appRuntimeConfig.runtimeOptions.includedFrameworks) { $runtimeVersion[$framework.name] = $framework.version }
    $netCoreRoot = Join-Path $nugetRoot "microsoft.netcore.app.runtime.win-x64/$($runtimeVersion['Microsoft.NETCore.App'])"
    $desktopRoot = Join-Path $nugetRoot "microsoft.windowsdesktop.app.runtime.win-x64/$($runtimeVersion['Microsoft.WindowsDesktop.App'])"
    $licenseTexts = [ordered]@{
        'dotnet-runtime-LICENSE.txt' = Join-Path $netCoreRoot 'LICENSE.TXT'
        'dotnet-runtime-THIRD-PARTY-NOTICES.txt' = Join-Path $netCoreRoot 'THIRD-PARTY-NOTICES.TXT'
        'dotnet-windowsdesktop-LICENSE.txt' = Join-Path $desktopRoot 'LICENSE'
        'Newtonsoft.Json-LICENSE.md' = Join-Path $nugetRoot 'newtonsoft.json/13.0.2/LICENSE.md'
        'NAudio-LICENSE.txt' = Join-Path $nugetRoot 'naudio/2.2.1/license.txt'
    }
    if (-not $SkipRenderer) {
        $licenseTexts['UniGLTF-UniVRM-LICENSE.md'] = Join-Path $repoRoot 'unity/Packages/com.vrmc.gltf/LICENSE.md'
        $licenseTexts['lilToon-LICENSE.txt'] = Join-Path $repoRoot 'unity/Packages/jp.lilxyzw.liltoon/LICENSE'
        $licenseTexts['lilToon-Third-Party-Notices.md'] = Join-Path $repoRoot 'unity/Packages/jp.lilxyzw.liltoon/Third Party Notices.md'
        $licenseTexts['LiberationSans-OFL.txt'] = Join-Path $repoRoot 'unity/Assets/TextMesh Pro/Fonts/LiberationSans - OFL.txt'
    }
    $licenseTextDir = Join-Path $stagedOutput 'licenses/texts'
    [IO.Directory]::CreateDirectory($licenseTextDir) | Out-Null
    foreach ($name in $licenseTexts.Keys) {
        if (-not (Test-Path -LiteralPath $licenseTexts[$name] -PathType Leaf)) { throw "Missing third-party license text for: $name" }
        [IO.File]::Copy($licenseTexts[$name], (Join-Path $licenseTextDir $name), $false)
    }

    # Final audit to guarantee no excluded paths exist anywhere in the staged output directory.
    $outputFiles = [Collections.Generic.List[IO.FileInfo]]::new()
    $agentFiles = [Collections.Generic.List[IO.FileInfo]]::new()
    $auditStack = [Collections.Generic.Stack[string]]::new()
    $auditStack.Push($stagedOutput)
    while ($auditStack.Count -gt 0) {
        foreach ($entry in Get-ChildItem -LiteralPath $auditStack.Pop() -Force) {
            $rel = $entry.FullName.Substring($stagedOutput.Length + 1)
            $relSlash = $rel.Replace('\', '/')
            if ($entry.PSIsContainer) {
                if (Test-SereneExcludedRelativePath -RelativePath $rel -IsDirectory $true) {
                    throw "Excluded directory found in output: $relSlash"
                }
                $auditStack.Push($entry.FullName)
            } else {
                if (Test-SereneExcludedRelativePath -RelativePath $rel -IsDirectory $false) {
                    throw "Excluded file found in output: $relSlash"
                }
                $outputFiles.Add($entry)
                if ($relSlash.StartsWith('agent/', [StringComparison]::OrdinalIgnoreCase)) {
                    $agentFiles.Add($entry)
                }
            }
        }
    }

    # The public package must not carry the profile path of the person who built it.
    $latin1 = [Text.Encoding]::GetEncoding(28591)
    $profilePath = $env:USERPROFILE.TrimEnd('\')
    foreach ($file in $outputFiles) {
        $text = $latin1.GetString([IO.File]::ReadAllBytes($file.FullName))
        foreach ($needle in @($latin1.GetString([Text.Encoding]::UTF8.GetBytes($profilePath)), $latin1.GetString([Text.Encoding]::Unicode.GetBytes($profilePath)))) {
            if ($text.IndexOf($needle, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
                throw "Build user's profile path found in output: $($file.FullName.Substring($stagedOutput.Length + 1))"
            }
        }
    }

    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem

    $zipStream = [IO.File]::Open($stagedZip, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)
    try {
        # No explicit name encoding: .NET then writes non-ASCII names (the Japanese quick-start file) as UTF-8 *with* the
        # language-encoding flag, so Explorer and Expand-Archive do not garble them (A9).
        $archive = [IO.Compression.ZipArchive]::new($zipStream, [IO.Compression.ZipArchiveMode]::Create, $false)
        try {
            foreach ($file in ($outputFiles | Sort-Object FullName)) {
                $relative = $file.FullName.Substring($stagedOutput.Length + 1).Replace('\', '/')
                [IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                    $archive,
                    $file.FullName,
                    "Serene/$relative",
                    [IO.Compression.CompressionLevel]::Optimal
                ) | Out-Null
            }
        } finally {
            $archive.Dispose()
        }
    } finally {
        $zipStream.Dispose()
    }

    $hash = (Get-FileHash -LiteralPath $stagedZip -Algorithm SHA256).Hash.ToLowerInvariant()
    $totalFiles = $outputFiles.Count
    $totalBytes = ($outputFiles | Measure-Object -Property Length -Sum).Sum
    if ($null -eq $totalBytes) { $totalBytes = 0 }
    $agentFileCount = $agentFiles.Count
    $agentBytes = ($agentFiles | Measure-Object -Property Length -Sum).Sum
    if ($null -eq $agentBytes) { $agentBytes = 0 }
    $zipBytes = (Get-Item -LiteralPath $stagedZip).Length

    $extSummary = Format-ExtensionSummary -Files $outputFiles.ToArray()
    $agentExtSummary = Format-ExtensionSummary -Files $agentFiles.ToArray()

    # Commit staged folder, archive and checksum only after all builds, checks and zip creation succeeded.
    if (Test-Path -LiteralPath $OutputDirectory) {
        throw "Output directory already exists: $(Get-RepoRelativePath -BasePath $repoRoot -TargetPath $OutputDirectory)"
    }
    if (Test-Path -LiteralPath $zipPath) {
        throw "Output archive already exists: $(Get-RepoRelativePath -BasePath $repoRoot -TargetPath $zipPath)"
    }
    if (Test-Path -LiteralPath $shaPath) {
        throw "Output checksum already exists: $(Get-RepoRelativePath -BasePath $repoRoot -TargetPath $shaPath)"
    }

    [IO.Directory]::Move($stagedOutput, $OutputDirectory)
    [IO.File]::Move($stagedZip, $zipPath)
    [IO.File]::WriteAllText($shaPath, "$hash  $([IO.Path]::GetFileName($zipPath))`n", [Text.UTF8Encoding]::new($false))

    $displayZip = Get-RepoRelativePath -BasePath $repoRoot -TargetPath $zipPath
    $displayDir = Get-RepoRelativePath -BasePath $repoRoot -TargetPath $OutputDirectory
    Write-Output "SERENE_PUBLISH_OK: $displayZip"
    Write-Output "Folder: $displayDir"
    Write-Output "Files: $totalFiles; TotalBytes: $totalBytes; ZipBytes: $zipBytes; SHA256: $hash"
    Write-Output "Extensions: $extSummary"
    Write-Output "AgentFiles: $agentFileCount; AgentBytes: $agentBytes; AgentExtensions: $agentExtSummary"
} finally {
    if (Test-Path -LiteralPath $stagingRoot) {
        Remove-Item -LiteralPath $stagingRoot -Recurse -Force
    }
}
