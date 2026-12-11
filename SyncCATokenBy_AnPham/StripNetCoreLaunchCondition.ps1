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

function Invoke-MsiSql([string]$query, [bool]$optional = $false) {
    try {
        $view = $db.OpenView($query)
        [void]$view.Execute()
        [void]$view.Close()
    } catch {
        if (-not $optional) {
            throw "MSI SQL failed for [$query]: $_"
        }
    }
}

# 1. Strip auto-injected .NET Core LaunchCondition (app is self-contained)
Invoke-MsiSql 'DELETE FROM `_VsdLaunchCondition` WHERE `Condition`=''VSDNETCoreAvailable''' $true
Invoke-MsiSql 'DELETE FROM `InstallUISequence` WHERE `Action`=''DIRCA_CheckNETCore'''
Invoke-MsiSql 'DELETE FROM `InstallUISequence` WHERE `Action`=''VSDCA_VsdLaunchConditions'''
Invoke-MsiSql 'DELETE FROM `InstallExecuteSequence` WHERE `Action`=''DIRCA_CheckNETCore'''
Invoke-MsiSql 'DELETE FROM `InstallExecuteSequence` WHERE `Action`=''VSDCA_VsdLaunchConditions'''
Invoke-MsiSql 'DELETE FROM `AdminUISequence` WHERE `Action`=''DIRCA_CheckNETCore''' $true
Invoke-MsiSql 'DELETE FROM `AdminUISequence` WHERE `Action`=''VSDCA_VsdLaunchConditions''' $true
Invoke-MsiSql 'DELETE FROM `AdminExecuteSequence` WHERE `Action`=''DIRCA_CheckNETCore''' $true
Invoke-MsiSql 'DELETE FROM `AdminExecuteSequence` WHERE `Action`=''VSDCA_VsdLaunchConditions''' $true
Invoke-MsiSql 'DELETE FROM `CustomAction` WHERE `Action`=''DIRCA_CheckNETCore'''
Invoke-MsiSql 'DELETE FROM `CustomAction` WHERE `Action`=''VSDCA_VsdLaunchConditions'''

# 2. Place RemoveExistingProducts IMMEDIATELY after InstallInitialize (1505) with NO script-generating actions
#    between InstallInitialize (1500) and RemoveExistingProducts (1505) — avoids MSI Error 2613.
Invoke-MsiSql 'UPDATE `InstallExecuteSequence` SET `Sequence`=1505 WHERE `Action`=''RemoveExistingProducts'''

# 3. Terminate running SyncCAToken_By_AnPham.exe before InstallValidate (1350, immediate)
#    and elevated after RemoveExistingProducts (1525, before AllocateRegistrySpace 1550 / InstallFiles 4000)
$cmdView = $db.OpenView('SELECT `Source` FROM `CustomAction` WHERE `Action`=''_8C2593DB_0A77_4FED_933A_97A353E3C169''')
[void]$cmdView.Execute()
$cmdRec = $cmdView.Fetch()
[string]$cmdBinaryKey = ''
if ($cmdRec -ne $null) {
    $cmdBinaryKey = ([string]$cmdRec.GetType().InvokeMember('StringData', 'GetProperty', $null, $cmdRec, 1)).Trim()
    [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($cmdRec)
}
[void]$cmdView.Close()

if (-not [string]::IsNullOrWhiteSpace($cmdBinaryKey)) {
    # Type 66 = Binary EXE (2) + Continue/IgnoreExitCode (64)
    Invoke-MsiSql 'DELETE FROM `CustomAction` WHERE `Action`=''CA_KillRunningUser'''
    Invoke-MsiSql ('INSERT INTO `CustomAction` (`Action`, `Type`, `Source`, `Target`) VALUES (''CA_KillRunningUser'', 66, ''' + $cmdBinaryKey + ''', ''/c taskkill /F /IM SyncCAToken_By_AnPham.exe >nul 2>&1'')')
    Invoke-MsiSql 'DELETE FROM `InstallExecuteSequence` WHERE `Action`=''CA_KillRunningUser'''
    Invoke-MsiSql 'INSERT INTO `InstallExecuteSequence` (`Action`, `Condition`, `Sequence`) VALUES (''CA_KillRunningUser'', '''', 1350)'

    # Type 3138 = Binary EXE (2) + Continue (64) + InScript/Deferred (1024) + NoImpersonate/SYSTEM (2048)
    Invoke-MsiSql 'DELETE FROM `CustomAction` WHERE `Action`=''CA_KillRunningSystem'''
    Invoke-MsiSql ('INSERT INTO `CustomAction` (`Action`, `Type`, `Source`, `Target`) VALUES (''CA_KillRunningSystem'', 3138, ''' + $cmdBinaryKey + ''', ''/c taskkill /F /IM SyncCAToken_By_AnPham.exe >nul 2>&1'')')
    Invoke-MsiSql 'DELETE FROM `InstallExecuteSequence` WHERE `Action`=''CA_KillRunningSystem'''
    Invoke-MsiSql 'INSERT INTO `InstallExecuteSequence` (`Action`, `Condition`, `Sequence`) VALUES (''CA_KillRunningSystem'', '''', 1525)'
}

# 4. Auto-launch SyncCAToken_By_AnPham.exe asynchronously when user clicks Close on FinishedForm
[string]$exeFileKey = ''
$fView = $db.OpenView('SELECT `File`, `FileName` FROM `File`')
[void]$fView.Execute()
while ($true) {
    $fRec = $fView.Fetch()
    if ($fRec -eq $null) { break }
    $fKey = ([string]$fRec.GetType().InvokeMember('StringData', 'GetProperty', $null, $fRec, 1)).Trim()
    $fName = [string]$fRec.GetType().InvokeMember('StringData', 'GetProperty', $null, $fRec, 2)
    [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($fRec)
    if ($fName -like '*|SyncCAToken_By_AnPham.exe' -or $fName -eq 'SyncCAToken_By_AnPham.exe') {
        $exeFileKey = $fKey
        break
    }
}
[void]$fView.Close()

if (-not [string]::IsNullOrWhiteSpace($exeFileKey)) {
    # Type 210 = Installed EXE (18) + Continue (64) + Async (128)
    Invoke-MsiSql 'DELETE FROM `CustomAction` WHERE `Action`=''CA_LaunchAppAfterInstall'''
    Invoke-MsiSql ('INSERT INTO `CustomAction` (`Action`, `Type`, `Source`, `Target`) VALUES (''CA_LaunchAppAfterInstall'', 210, ''' + $exeFileKey + ''', '''')')
    Invoke-MsiSql 'DELETE FROM `InstallUISequence` WHERE `Action`=''CA_LaunchAppAfterInstall'''
    Invoke-MsiSql 'DELETE FROM `ControlEvent` WHERE `Dialog_`=''FinishedForm'' AND `Control_`=''CloseButton'' AND `Event`=''DoAction'' AND `Argument`=''CA_LaunchAppAfterInstall'''
    Invoke-MsiSql 'UPDATE `ControlEvent` SET `Ordering`=1 WHERE `Dialog_`=''FinishedForm'' AND `Control_`=''CloseButton'' AND `Event`=''EndDialog'''
    Invoke-MsiSql 'INSERT INTO `ControlEvent` (`Dialog_`, `Control_`, `Event`, `Argument`, `Condition`, `Ordering`) VALUES (''FinishedForm'', ''CloseButton'', ''DoAction'', ''CA_LaunchAppAfterInstall'', ''NOT (REMOVE~="ALL")'', 0)'
}

[void]$db.Commit()
[void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($db)
[void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($installer)

Write-Host "Patched self-contained MSI (launch condition stripped, clean upgrade and auto-launch configured): $resolvedPath"
