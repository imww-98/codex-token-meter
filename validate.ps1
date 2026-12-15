param([switch]$Live,[switch]$Demo)
$ErrorActionPreference='Stop'
Set-Location -LiteralPath $PSScriptRoot
$fx=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$csc=Join-Path $fx 'csc.exe'
New-Item -ItemType Directory -Path '.\bin' -Force | Out-Null
& $csc /nologo /target:winexe /main:CodexMeter.TestEntry /platform:x64 /optimize+ /codepage:65001 /out:bin\Checks.exe /resource:Panel.xaml,Panel.xaml "/lib:$fx\WPF" /r:PresentationCore.dll,PresentationFramework.dll,WindowsBase.dll,System.Xaml.dll,System.Drawing.dll,System.Windows.Forms.dll,System.Web.Extensions.dll Validation.cs Demo.cs Program.cs Dock.cs Usage.cs Selection.cs
if($LASTEXITCODE){throw "Test compiler failed"}
$dir=Join-Path $PSScriptRoot ("bin\test-"+[guid]::NewGuid().ToString('N'))
$options=@('"'+$dir+'"')
if($Live){ $options+='--live' }
if($Demo){ $options+='--demo' }
$tests=Start-Process -FilePath (Resolve-Path '.\bin\Checks.exe').Path -ArgumentList $options -PassThru -Wait -WindowStyle Hidden
Get-Content -LiteralPath (Join-Path $dir 'tests.txt')
if($tests.ExitCode){throw "Tests failed"}
if($Demo){
    $docs=Join-Path $PSScriptRoot 'docs'
    New-Item -ItemType Directory -Path $docs -Force | Out-Null
    foreach($image in @('titlebar.png','details.png','today.png')){
        Copy-Item -LiteralPath (Join-Path $dir $image) -Destination (Join-Path $docs $image) -Force
    }
}
