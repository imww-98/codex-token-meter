param([switch]$EnableLoginStart)
$ErrorActionPreference = 'Stop'
$root = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Programs\CodexMeter'
$links = @((Join-Path ([Environment]::GetFolderPath('Programs')) 'Codex 用量计.lnk'),(Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'Codex 用量计.lnk'))
$exe = Join-Path $root 'CodexMeter.exe'
$uninstaller = Join-Path $root 'Uninstall.ps1'
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\CodexMeter'
$build = Join-Path $PSScriptRoot 'bin\CodexMeter.exe'
if(-not (Test-Path -LiteralPath $build -PathType Leaf)){throw 'Run build.ps1 first.'}
$wsh = New-Object -ComObject WScript.Shell
foreach($link in $links) {
    if((Test-Path -LiteralPath $link) -and ($wsh.CreateShortcut($link).TargetPath -ne $exe)){ throw ('Existing shortcut: '+$link) }
}
$installed = (Get-ItemProperty -LiteralPath $key -Name 'InstallLocation' -ErrorAction SilentlyContinue).InstallLocation
if(((Test-Path -LiteralPath $exe) -or (Test-Path -LiteralPath $key) -or (Test-Path -LiteralPath $uninstaller)) -and ($installed -ne $root)){ throw 'Existing installation is not recognized.' }
$running = @(Get-Process -Name 'CodexMeter' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe })
if($running.Count) {
    Start-Process -FilePath $exe -ArgumentList '--exit' -WindowStyle Hidden -Wait
    foreach($p in $running){if(-not $p.WaitForExit(8000)){throw 'Close Codex Meter before updating.'}}
}
New-Item -ItemType Directory -Path $root -Force | Out-Null
Copy-Item -LiteralPath $build -Destination $exe -Force
[IO.File]::WriteAllText($uninstaller,[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Uninstall.ps1')),[Text.UTF8Encoding]::new($true))
foreach($link in $links){
    $s = $wsh.CreateShortcut($link)
    $s.TargetPath = $exe
    $s.WorkingDirectory = $root
    $s.IconLocation = $exe+',0'
    $s.Description = 'Codex 用量计 · 自动显示当前对话和今日 Token 用量'
    $s.Save()
}
$ps = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
$props = @{
    DisplayName='Codex 用量计'
    DisplayVersion='1.2.0'
    InstallLocation=$root
    Publisher='本机定制工具'
    DisplayIcon=$exe+',0'
    UninstallString=('"'+$ps+'" -NoProfile -NonInteractive -WindowStyle Hidden -File "'+$uninstaller+'"')
}
New-Item -Path $key -Force | Out-Null
foreach($name in $props.Keys){New-ItemProperty -LiteralPath $key -Name $name -Value $props[$name] -PropertyType String -Force | Out-Null}
$kb=[int][Math]::Ceiling(((Get-Item -LiteralPath $exe).Length+(Get-Item -LiteralPath $uninstaller).Length)/1024)
New-ItemProperty -LiteralPath $key -Name 'EstimatedSize' -Value $kb -PropertyType DWord -Force | Out-Null
foreach($name in 'NoModify','NoRepair'){New-ItemProperty -LiteralPath $key -Name $name -Value 1 -PropertyType DWord -Force | Out-Null}
if($EnableLoginStart){
    $startupKey='HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    if(-not (Test-Path -LiteralPath $startupKey)){New-Item -Path $startupKey -Force | Out-Null}
    $oldValue=(Get-ItemProperty -LiteralPath $startupKey -Name 'CodexMeter' -ErrorAction SilentlyContinue).CodexMeter
    if($oldValue -and $oldValue -ne ('"'+$exe+'"')){throw 'Existing startup entry belongs to a different application.'}
    New-ItemProperty -LiteralPath $startupKey -Name 'CodexMeter' -Value ('"'+$exe+'"') -PropertyType String -Force | Out-Null
}
$p=Start-Process -FilePath $exe -WorkingDirectory $root -PassThru
if($p.WaitForExit(1200) -and $p.ExitCode -ne 0){throw 'Startup failed'}
[pscustomobject]@{Program=$exe;Launched=$p.Id;SizeKB=$kb;Shortcuts=$links;Uninstall=(Get-ItemProperty -LiteralPath $key).DisplayName} | Format-List
