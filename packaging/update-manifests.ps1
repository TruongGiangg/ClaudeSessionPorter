[CmdletBinding()]
param(
    [ValidateSet('All', 'WinGet', 'Scoop')]
    [string]$Package = 'All',

    [ValidatePattern('^v(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)$')]
    [string]$Tag,

    [string]$OutputDirectory = $PSScriptRoot
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$repository = 'TruongGiangg/ClaudeSessionPorter'

function Get-ReleaseAsset([string[]]$Names) {
    $assets = @($release.assets | Where-Object { $_.name -cin $Names -and $_.state -eq 'uploaded' })
    if ($assets.Count -ne 1) {
        throw "Expected one uploaded asset on ${releaseTag}: $($Names -join ' or '). Found $($assets.Count)."
    }
    $asset = $assets[0]
    $expectedUrl = "https://github.com/$repository/releases/download/$releaseTag/$($asset.name)"
    if ($asset.browser_download_url -cne $expectedUrl) {
        throw "Unexpected download URL for $($asset.name)."
    }
    return $asset
}

function Get-ReleaseAssetSha256($Asset) {
    if ($Asset.digest -match '^sha256:([0-9a-f]{64})$') {
        return $Matches[1].ToUpperInvariant()
    }

    # Older releases may omit the asset digest.
    $download = [IO.Path]::GetTempFileName()
    try {
        Invoke-WebRequest -UseBasicParsing -TimeoutSec 180 -Uri $Asset.browser_download_url -OutFile $download
        return (Get-FileHash -LiteralPath $download -Algorithm SHA256).Hash
    }
    finally {
        Remove-Item -LiteralPath $download
    }
}

$releasePath = 'latest'
if ($Tag) { $releasePath = "tags/$Tag" }
$release = Invoke-RestMethod -Uri "https://api.github.com/repos/$repository/releases/$releasePath" -TimeoutSec 30
$releaseTag = $release.tag_name
if ($release.draft -or $release.prerelease -or
    $releaseTag -cnotmatch '^v(?<version>(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*))$') {
    throw "Expected a published stable release tagged vMAJOR.MINOR.PATCH. Received '$releaseTag'."
}
$version = $Matches.version
$generated = @{}

if ($Package -in 'All', 'WinGet') {
    $asset = Get-ReleaseAsset @("SessionPorter-$version-win-x64.msi", "SessionPorter-$version.0-win-x64.msi")
    $sha256 = Get-ReleaseAssetSha256 $asset
    foreach ($name in @('TruongGiangg.SessionPorter.yaml', 'TruongGiangg.SessionPorter.installer.yaml', 'TruongGiangg.SessionPorter.locale.en-US.yaml')) {
        $relativePath = "winget/$name"
        $yaml = [IO.File]::ReadAllText((Join-Path $PSScriptRoot $relativePath))
        $yaml = $yaml -creplace '(?m)^PackageVersion: [^\r\n]+', "PackageVersion: $version"
        if ($name -like '*.installer.yaml') {
            $yaml = $yaml -creplace '(?m)^    InstallerUrl: [^\r\n]+', "    InstallerUrl: $($asset.browser_download_url)"
            $yaml = $yaml -creplace '(?m)^    InstallerSha256: [^\r\n]+', "    InstallerSha256: $sha256"
        }
        $generated[$relativePath] = $yaml
    }
}

if ($Package -in 'All', 'Scoop') {
    $asset = Get-ReleaseAsset @("SessionPorter-$version-win-x64-portable.zip")
    $relativePath = 'scoop/session-porter.json'
    $manifest = Get-Content -LiteralPath (Join-Path $PSScriptRoot $relativePath) -Raw | ConvertFrom-Json
    $manifest.version = $version
    $manifest.architecture.'64bit'.url = $asset.browser_download_url
    $manifest.architecture.'64bit'.hash = (Get-ReleaseAssetSha256 $asset).ToLowerInvariant()
    if ($manifest.version -ne '0.0.0' -and $manifest.notes -like 'Template.*') {
        $manifest.PSObject.Properties.Remove('notes')
    }
    $generated[$relativePath] = (ConvertTo-Json -InputObject $manifest -Depth 10) + [Environment]::NewLine
}

# Resolve every requested asset and prepare all content before writing the manifests.
$outputRoot = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
foreach ($relativePath in ($generated.Keys | Sort-Object)) {
    $path = Join-Path $outputRoot $relativePath
    [IO.Directory]::CreateDirectory((Split-Path -Parent $path)) | Out-Null
    [IO.File]::WriteAllText($path, $generated[$relativePath])
    Write-Output "Updated $path"
}
