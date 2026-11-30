$ErrorActionPreference = 'Stop'

function Find-AdvancedInstaller {
    if ($env:ADVINST_COM -and (Test-Path -LiteralPath $env:ADVINST_COM -PathType Leaf)) {
        return $env:ADVINST_COM
    }

    $command = Get-Command AdvancedInstaller.com -ErrorAction SilentlyContinue
    if ($command) {
        return $command.Source
    }

    $uninstallKeys = @(
        'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*'
        'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*'
        'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*'
    )
    $installations = Get-ItemProperty $uninstallKeys -ErrorAction SilentlyContinue |
        Where-Object { $_.DisplayName -like 'Advanced Installer*' -and $_.InstallLocation } |
        Sort-Object { try { [version]$_.DisplayVersion } catch { [version]'0.0' } } -Descending
    foreach ($installation in $installations) {
        foreach ($relative in @('bin\x86\AdvancedInstaller.com', 'bin\x64\AdvancedInstaller.com')) {
            $candidate = Join-Path $installation.InstallLocation $relative
            if (Test-Path -LiteralPath $candidate -PathType Leaf) {
                return $candidate
            }
        }
    }
    throw 'AdvancedInstaller.com was not found. Set ADVINST_COM to the installed command-line tool.'
}

function Invoke-BuildTool([string]$Executable, [string[]]$Arguments) {
    & $Executable @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Executable exited with code $LASTEXITCODE."
    }
}

function Reset-GeneratedDirectory([string]$Name) {
    $directory = Join-Path $workDirectory $Name
    if (Test-Path -LiteralPath $directory) {
        $item = Get-Item -LiteralPath $directory -Force
        if (!$item.PSIsContainer -or $item.Parent.FullName -ne $workDirectory -or
            ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Unexpected build directory: $directory"
        }
        Remove-Item -LiteralPath $item.FullName -Recurse
    }
    [IO.Directory]::CreateDirectory($directory).FullName
}

$repo = Split-Path $PSScriptRoot -Parent
$projectFile = Join-Path $PSScriptRoot 'session-porter.aip'
$workDirectory = [IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot 'obj')).FullName
if ((Get-Item -LiteralPath $workDirectory -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
    throw 'The installer build directory must not be a junction or symbolic link.'
}
$installer = Find-AdvancedInstaller
$lock = [IO.File]::Open((Join-Path $workDirectory 'build.lock'), 'OpenOrCreate', 'ReadWrite', 'None')

Push-Location $repo
try {
    $payload = Reset-GeneratedDirectory 'payload'
    $cliPublish = Reset-GeneratedDirectory 'cli-publish'
    $packageDirectory = Reset-GeneratedDirectory 'package'

    $publishArgs = @('-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
        '-p:DebugType=None', '-p:DebugSymbols=false', '--nologo')
    Invoke-BuildTool 'dotnet' (@('publish', 'src/ClaudeSessionPorter.App/ClaudeSessionPorter.App.csproj',
        '-o', $payload) + $publishArgs)
    Invoke-BuildTool 'dotnet' (@('publish', 'src/ClaudeSessionPorter.Cli/ClaudeSessionPorter.Cli.csproj',
        '-o', $cliPublish) + $publishArgs)

    # The two applications share the same self-contained .NET runtime and Core dependencies.
    $cli = 'ClaudeSessionPorter.Cli'
    foreach ($extension in @('.dll', '.deps.json', '.runtimeconfig.json')) {
        Copy-Item -LiteralPath (Join-Path $cliPublish ($cli + $extension)) -Destination $payload
    }
    Copy-Item -LiteralPath (Join-Path $cliPublish ($cli + '.exe')) -Destination (Join-Path $payload 'csp.exe')

    $assembly = Join-Path $payload 'SessionPorter.dll'
    $version = [Reflection.AssemblyName]::GetAssemblyName($assembly).Version
    if ($version.Major -gt 255 -or $version.Minor -gt 255 -or $version.Build -gt 65535 -or $version.Revision -gt 65535) {
        throw "SessionPorter AssemblyVersion $version is outside the Windows Installer version range."
    }

    $versionText = $version.ToString(4)
    $msiName = "SessionPorter-$versionText-win-x64.msi"
    [xml]$project = [IO.File]::ReadAllText($projectFile)
    $upgradeCode = $project.SelectSingleNode('/DOCUMENT/COMPONENT/ROW[@Property="UpgradeCode"]').GetAttribute('Value')
    $productCode = [guid]::NewGuid().ToString('B').ToUpperInvariant()
    $commandsPath = Join-Path $workDirectory 'build.aic'
    $commands = @(
        ';aic'
        "SetVersion $versionText -noprodcode"
        "SetProductCode -langid 1033 -guid $productCode"
        # A dedicated inclusive range replaces an earlier MSI of the same AssemblyVersion.
        "AddUpgradeCode $upgradeCode -min_ver $versionText -include_min_ver -max_ver $versionText -include_max_ver -property_name CSP_SAMEVERSION -enable_migrate"
        "SetPackageName $msiName -buildname DefaultBuild"
        ('SetOutputLocation -buildname DefaultBuild -path "{0}"' -f $packageDirectory)
        'Rebuild'
    )
    [IO.File]::WriteAllLines($commandsPath, $commands, [Text.Encoding]::Unicode)
    Write-Host "Building Session Porter $versionText with Advanced Installer."
    Invoke-BuildTool $installer @('/execute', $projectFile, $commandsPath)

    $built = Join-Path $packageDirectory $msiName
    if (!(Test-Path -LiteralPath $built -PathType Leaf)) {
        throw "Advanced Installer did not produce $msiName."
    }
    $outputDirectory = [IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot 'bin')).FullName
    $output = Join-Path $outputDirectory $msiName
    if ([IO.File]::Exists($output)) {
        $previous = Join-Path $packageDirectory 'previous-output.msi'
        [IO.File]::Replace($built, $output, $previous)
        [IO.File]::Delete($previous)
    } else {
        [IO.File]::Move($built, $output)
    }
    Write-Host "Installer: $output"
}
finally {
    Pop-Location
    $lock.Dispose()
}
