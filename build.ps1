$ErrorActionPreference='Stop'
Set-Location -LiteralPath $PSScriptRoot
$fx=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$csc=Join-Path $fx 'csc.exe'
New-Item -ItemType Directory -Path '.\bin' -Force | Out-Null
& $csc /nologo /optimize+ /codepage:65001 /r:System.Drawing.dll /out:bin\Icon.exe Icon.cs
if($LASTEXITCODE){throw "Icon compiler failed"}
& '.\bin\Icon.exe'
if($LASTEXITCODE){throw "Icon renderer failed"}
& $csc /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /win32icon:Meter.ico /out:bin\CodexMeter.exe /resource:Panel.xaml,Panel.xaml "/lib:$fx\WPF" /r:PresentationCore.dll,PresentationFramework.dll,WindowsBase.dll,System.Xaml.dll,System.Drawing.dll,System.Windows.Forms.dll,System.Web.Extensions.dll Program.cs Dock.cs Usage.cs Selection.cs
if($LASTEXITCODE){throw "Application compiler failed"}
Get-Item -LiteralPath '.\bin\CodexMeter.exe' | Select-Object Name,Length,LastWriteTime
