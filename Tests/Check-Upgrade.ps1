param(
    [Parameter(Mandatory)][string]$Previous,
    [Parameter(Mandatory)][string]$Current
)

$ErrorActionPreference = 'Stop'
$Previous = (Get-Item -LiteralPath $Previous).FullName
$Current = (Get-Item -LiteralPath $Current).FullName
if ([version](Get-Item $Previous).VersionInfo.FileVersion -ge [version](Get-Item $Current).VersionInfo.FileVersion) {
    throw 'Expected two builds in ascending version order.'
}
$existing = $null
if ([System.Threading.EventWaitHandle]::TryOpenExisting('Local\keenetic-client.show-window', [ref]$existing)) {
    $existing.Dispose()
    throw 'Close the running client before testing.'
}

function Start-LoginProbe([string]$File) {
    # A separate loopback address keeps the test on the login screen.
    Start-Process -FilePath $File -ArgumentList '--startup','http://127.0.0.1:49999' -WindowStyle Hidden -PassThru
}

function Assert-LoginWindow([System.Diagnostics.Process]$Client) {
    for ($i = 0; $i -lt 100; $i++) {
        $Client.Refresh()
        if ($Client.HasExited) { throw "Unexpected exit of process $($Client.Id)" }
        if ($Client.MainWindowTitle -eq 'keenetic-client') { return }
        Start-Sleep -Milliseconds 100
    }
    throw 'Login window did not open.'
}

$old = $new = $copy = $null
try {
    $old = Start-LoginProbe $Previous
    Assert-LoginWindow $old
    $new = Start-LoginProbe $Current
    if (!$old.WaitForExit(10000)) { throw 'Older build did not exit.' }
    Assert-LoginWindow $new
    foreach ($path in @($Current, $Previous)) {
        $copy = Start-LoginProbe $path
        if (!$copy.WaitForExit(10000)) { throw "Duplicate remained open: $path" }
        Assert-LoginWindow $new
    }
    Write-Output 'PASS upgrade, duplicate and downgrade protection'
}
finally {
    foreach ($client in @($copy, $new, $old)) {
        if ($null -ne $client -and !$client.HasExited) {
            $client.Refresh()
            [void]$client.CloseMainWindow()
            [void]$client.WaitForExit(3000)
        }
    }
}
