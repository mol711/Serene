# Pure-ASCII exclusion rules shared by Publish-Serene.ps1 and RegressionTests (A9).

function Test-SereneExcludedDirectoryName {
    param(
        [Parameter(Mandatory = $true)]
        [AllowEmptyString()]
        [string]$Name
    )

    if ([string]::IsNullOrWhiteSpace($Name)) { return $true }
    if ($Name -match '(?i)DoNotShip') { return $true }
    if ($Name -match '(?i)BackUpThisFolder_ButDontShipItWith') { return $true }
    if ($Name -in @('PrivateAssets', 'IKUSIA', '.git', 'logs')) { return $true }
    return $false
}

function Test-SereneExcludedFileName {
    param(
        [Parameter(Mandatory = $true)]
        [AllowEmptyString()]
        [string]$Name
    )

    if ([string]::IsNullOrWhiteSpace($Name)) { return $true }
    if ($Name -match '(?i)^\.env($|\.)') { return $true }
    if ($Name -match '^~\$') { return $true }
    if ($Name -match '(?i)^(gemini_api_key|serene_gemini_api_key|api[_-]?key)(\..+)?$') { return $true }

    $excludedNames = @(
        'settings.json',
        'settings.json.bak',
        'conversations.json',
        'conversations.json.bak',
        'secrets.json',
        'secrets.dat',
        'secrets.dat.bak',
        'appsettings.development.json',
        'PrivateAssets.meta',
        'IKUSIA.meta'
    )
    if ($Name -in $excludedNames) { return $true }

    $extension = [IO.Path]::GetExtension($Name)
    $excludedExtensions = @(
        '.pdb',
        '.dbg',
        '.log',
        '.tmp',
        '.user',
        '.bak',
        '.env',
        '.key',
        '.pem',
        '.pfx'
    )
    if ($extension -in $excludedExtensions) { return $true }
    return $false
}

function Test-SereneExcludedRelativePath {
    param(
        [Parameter(Mandatory = $true)]
        [AllowEmptyString()]
        [string]$RelativePath,
        [bool]$IsDirectory = $false
    )

    if ([string]::IsNullOrWhiteSpace($RelativePath)) { return $true }
    $normalized = $RelativePath.Replace('\', '/').Trim('/')
    if ([string]::IsNullOrEmpty($normalized)) { return $true }

    $segments = $normalized.Split('/')
    if ($IsDirectory) {
        foreach ($segment in $segments) {
            if (Test-SereneExcludedDirectoryName -Name $segment) { return $true }
        }
        return $false
    }

    for ($i = 0; $i -lt ($segments.Length - 1); $i++) {
        if (Test-SereneExcludedDirectoryName -Name $segments[$i]) { return $true }
    }
    return (Test-SereneExcludedFileName -Name $segments[$segments.Length - 1])
}
