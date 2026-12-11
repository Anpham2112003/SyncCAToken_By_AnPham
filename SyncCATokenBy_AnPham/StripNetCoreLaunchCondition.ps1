param(
    [Parameter(Mandatory = $true)]
    [string]$MsiPath
)

$ErrorActionPreference = "Stop"

if (-not (Test-Path -LiteralPath $MsiPath)) {
    throw "MSI file not found: $MsiPath"
}

$resolvedPath = (Resolve-Path -LiteralPath $MsiPath).Path
$installer = New-Object -ComObject WindowsInstaller.Installer
$db = $installer.OpenDatabase($resolvedPath, 1) # msiOpenDatabaseModeTransact

function Invoke-MsiDelete([string]$query) {
    try {
        $view = $db.OpenView($query)
        $view.Execute()
        $view.Close()
    } catch {
        # Table may not exist in all MSI variants
    }
}

Invoke-MsiDelete "DELETE FROM `_VsdLaunchCondition` WHERE `Condition`='VSDNETCoreAvailable'"
Invoke-MsiDelete "DELETE FROM `InstallUISequence` WHERE `Action`='DIRCA_CheckNETCore'"
Invoke-MsiDelete "DELETE FROM `InstallUISequence` WHERE `Action`='VSDCA_VsdLaunchConditions'"
Invoke-MsiDelete "DELETE FROM `InstallExecuteSequence` WHERE `Action`='DIRCA_CheckNETCore'"
Invoke-MsiDelete "DELETE FROM `InstallExecuteSequence` WHERE `Action`='VSDCA_VsdLaunchConditions'"
Invoke-MsiDelete "DELETE FROM `AdminUISequence` WHERE `Action`='DIRCA_CheckNETCore'"
Invoke-MsiDelete "DELETE FROM `AdminUISequence` WHERE `Action`='VSDCA_VsdLaunchConditions'"
Invoke-MsiDelete "DELETE FROM `AdminExecuteSequence` WHERE `Action`='DIRCA_CheckNETCore'"
Invoke-MsiDelete "DELETE FROM `AdminExecuteSequence` WHERE `Action`='VSDCA_VsdLaunchConditions'"
Invoke-MsiDelete "DELETE FROM `CustomAction` WHERE `Action`='DIRCA_CheckNETCore'"
Invoke-MsiDelete "DELETE FROM `CustomAction` WHERE `Action`='VSDCA_VsdLaunchConditions'"

$db.Commit()
[System.Runtime.InteropServices.Marshal]::ReleaseComObject($db) | Out-Null
[System.Runtime.InteropServices.Marshal]::ReleaseComObject($installer) | Out-Null

Write-Host "Stripped .NET Core LaunchCondition from self-contained MSI: $resolvedPath"
