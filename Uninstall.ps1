$ErrorActionPreference = 'Stop'
$root = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Programs\CodexMeter'
if ([IO.Path]::GetFullPath($PSScriptRoot) -ne [IO.Path]::GetFullPath($root)) {throw 'Wrong application directory'}
$exe = Join-Path $root 'CodexMeter.exe'
$links = @((Join-Path ([Environment]::GetFolderPath('Programs')) 'Codex 用量计.lnk'),(Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'Codex 用量计.lnk'))
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\CodexMeter'
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$wsh = New-Object -ComObject WScript.Shell
if(Test-Path -LiteralPath $exe) {
    $running = @(Get-Process -Name 'CodexMeter' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe })
    if($running.Count) {
        Start-Process -FilePath $exe -ArgumentList '--exit' -WindowStyle Hidden -Wait
        foreach($p in $running){if(-not $p.WaitForExit(8000)){throw 'Close Codex Meter before uninstalling.'}}
    }
}
foreach($link in $links) {
    if((Test-Path -LiteralPath $link) -and ($wsh.CreateShortcut($link).TargetPath -eq $exe)){ Remove-Item -LiteralPath $link -Force }
}
$startup = (Get-ItemProperty -LiteralPath $run -Name 'CodexMeter' -ErrorAction SilentlyContinue).CodexMeter
if($startup -eq ('"'+$exe+'"')){ Remove-ItemProperty -LiteralPath $run -Name 'CodexMeter' }
if(Test-Path -LiteralPath $exe){ Remove-Item -LiteralPath $exe -Force }
if((Get-ItemProperty -LiteralPath $key -Name 'InstallLocation' -ErrorAction SilentlyContinue).InstallLocation -eq $root) {Remove-Item -LiteralPath $key -Force}
$settings = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'CodexMeter\options.ini'
if(Test-Path -LiteralPath $settings){Remove-Item -LiteralPath $settings -Force}
Set-Location -LiteralPath ([Environment]::GetFolderPath('LocalApplicationData'))
Remove-Item -LiteralPath (Join-Path $root 'Uninstall.ps1') -Force
foreach($dir in @($root,(Split-Path -Parent $settings))) {
    if((Test-Path -LiteralPath $dir -PathType Container) -and @(Get-ChildItem -LiteralPath $dir -Force).Count -eq 0){
        [IO.Directory]::Delete($dir,$false)
    }
}
