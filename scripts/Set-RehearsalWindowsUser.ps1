param(
    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9-]{1,20}$')][string]$Name,
    [switch]$Remove
)
$ErrorActionPreference = 'Stop'
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (!$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this script as an administrator.'
}
Import-Module (Join-Path $PSScriptRoot 'Lib.psm1') -Force
Import-PdmConfig | Out-Null
$secret = 'G14_WINDOWS_TEST_PASSWORD'
$label = 'Temporary 6147 PDM rehearsal account'
$account = Get-LocalUser -Name $Name -ErrorAction SilentlyContinue
if ($account -and $account.Description -ne $label) {
    throw 'A different Windows account already uses this name.'
}
if ($Remove) {
    if ($account) {
        $profile = Get-CimInstance Win32_UserProfile -Filter "SID='$($account.SID.Value)'"
        if ($profile -and ($profile.Loaded -or $profile.Special)) {
            throw 'Close the rehearsal session before removing the account.'
        }
        if ($profile) { $profile | Remove-CimInstance }
        Remove-LocalUser -SID $account.SID
    }
    if (Test-PdmSecretDefined $secret) { Set-PdmSecret $secret '' }
    Write-Output 'Removed the temporary Windows account.'
    exit
}
if (!$account) {
    $bytes = New-Object byte[] 32
    $random = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $random.GetBytes($bytes) } finally { $random.Dispose() }
    Set-PdmSecret $secret ('Aa1!' + [Convert]::ToBase64String($bytes))
    $password = ConvertTo-SecureString (Get-PdmSecret $secret) -AsPlainText -Force
    $account = New-LocalUser -Name $Name -Password $password -Description $label -PasswordNeverExpires
}
$users = Get-LocalGroupMember -SID S-1-5-32-545
if ($account.SID.Value -notin $users.SID.Value) {
    Add-LocalGroupMember -SID S-1-5-32-545 -Member $account.SID
}
if ($account.SID.Value -in (Get-LocalGroupMember -SID S-1-5-32-544).SID.Value) {
    throw 'The rehearsal account must be a standard Windows account.'
}
Write-Output "Standard Windows rehearsal account ready: $Name"
