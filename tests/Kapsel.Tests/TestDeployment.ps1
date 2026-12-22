# Windows PowerShell 5.1. The parent test owns the ephemeral certificate and
# always removes it, even if a deployment step or this cleanup script fails.
param(
    [Parameter(Mandatory)][ValidateSet('Check','Install','Upgrade','Remove')][string]$Action,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{16}$')][string]$Tag,
    [Parameter(Mandatory)][ValidatePattern('^http://127\.0\.0\.1:[0-9]{4,5}$')][string]$Origin
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$name = "org.awaui.KapselTest.$Tag"
$publisher = "CN=KapselUpgrade-$Tag"
$uri = "$Origin/desktop.appinstaller"
$state = Join-Path $PSScriptRoot 'family.txt'

function Get-Fixture {
    $p = Get-AppxPackage -Name $name
    if ($p -and ($p.Name -cne $name -or $p.Publisher -cne $publisher -or $p.Version -notin '1.0.0.0','1.0.1.0')) {
        throw 'Unexpected package identity; refusing to touch it.'
    }
    return $p
}

if ($Action -eq 'Check') {
    Get-Command Add-AppxPackage,Remove-AppxPackage,Get-AppxPackage | Out-Null
    if ((Get-AppxPackage -AllUsers -Name $name) -or (Test-Path "$env:LOCALAPPDATA\Packages\${name}_*")) {
        throw 'Test identity is already in use.'
    }
    return
}
if ($Action -eq 'Remove') {
    $p = Get-Fixture
    if ($p) { Remove-AppxPackage -Package $p.PackageFullName }
    # User data removal can finish slightly after Remove-AppxPackage returns.
    for ($i = 0; $i -lt 20 -and (Test-Path "$env:LOCALAPPDATA\Packages\${name}_*\LocalState\$Tag.txt"); $i++) {
        Start-Sleep -Milliseconds 250
    }
    if (Get-AppxPackage -AllUsers -Name $name) { throw 'Test package still registered.' }
    if (Test-Path "$env:LOCALAPPDATA\Packages\${name}_*\LocalState\$Tag.txt") { throw 'Test data not removed.' }
    Write-Output "No remaining test registration or data marker for $name."
    return
}

$upgrade = $Action -eq 'Upgrade'
$before = Get-Fixture
if ($upgrade) {
    $version = '1.0.1'
    $family = Get-Content -LiteralPath $state -Raw
    if ($before.Version -cne '1.0.0.0' -or $before.PackageFamilyName -cne $family) { throw 'Previous version not registered.' }
    # Ask Windows, not the Kapsel client, whether the installed package sees an update.
    # This diagnostic is optional on older Appx modules; actual registration is mandatory.
    if (Get-Command Get-AppxPackageAutoUpdateSettings -ErrorAction SilentlyContinue) {
        try {
            $settings = Get-AppxPackageAutoUpdateSettings -PackageFamilyName $family -ShowUpdateAvailability
            foreach ($property in $settings.PSObject.Properties) {
                if ($property.Name -match '^(AppInstallerUri|OnLaunch|HoursBetweenUpdateChecks|.*Availability)$') {
                    Write-Output "Windows $($property.Name)=$($property.Value)"
                }
            }
        } catch { Write-Output "Windows update diagnostics unavailable: $($_.Exception.HResult)" }
    }
} else {
    $version = '1.0.0'
    if ($before) { throw 'Expected a fresh install.' }
}
Add-AppxPackage -Path $uri -AppInstallerFile -LimitToExistingPackages:$upgrade
$p = Get-Fixture
if ($p.Version -cne "$version.0" -or $p.Status -ne 'Ok' -or $p.IsDevelopmentMode -or $p.Architecture -ne 'X64') {
    throw "Unexpected registration after $Action"
}
if ($upgrade -and @(Get-AppxPackage -Name $name).Count -ne 1) { throw 'Expected one current-user registration after upgrade.' }
$expected = Get-FileHash -LiteralPath "$PSScriptRoot\win-x64-$version\publish\Hello.dll"
$installed = Get-FileHash -LiteralPath (Join-Path $p.InstallLocation 'Hello.dll')
if ($installed.Hash -cne $expected.Hash) { throw 'Installed executable assembly differs from the signed payload.' }
$local = Join-Path $env:LOCALAPPDATA "Packages\$($p.PackageFamilyName)\LocalState"
$marker = Join-Path $local "$Tag.txt"
if ($upgrade) {
    if ($p.PackageFamilyName -cne $family -or (Get-Content -LiteralPath $marker -Raw) -cne $Tag) { throw 'User data or family changed.' }
    Write-Output 'Package family unchanged; LocalState marker preserved.'
} else {
    Set-Content -LiteralPath $state -Value $p.PackageFamilyName -NoNewline
    if (!(Test-Path -LiteralPath $local)) { New-Item -ItemType Directory -Path $local -Force | Out-Null }
    New-Item -ItemType File -Path $marker -Value $Tag | Out-Null
}
Write-Output "$Action $($p.PackageFullName) status=$($p.Status) signature=$($p.SignatureKind) SHA256=$($installed.Hash)"
