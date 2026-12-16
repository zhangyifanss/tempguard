param([string]$dir = $PSScriptRoot)
$ErrorActionPreference = 'Stop'

$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $csc)) { $csc = 'C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (!(Test-Path -LiteralPath $csc)) { throw '未找到 .NET Framework 4 编译器 csc.exe' }

Get-Process -Name TempGuard -ErrorAction SilentlyContinue | ForEach-Object { Stop-Process -Id $_.Id -Force }
Start-Sleep -Seconds 2

& $csc /nologo /target:winexe /platform:x64 /optimize `
  /out:"$dir\TempGuard.exe" `
  "/win32manifest:$dir\src\app.manifest" `
  "/win32icon:$dir\src\installer.ico" `
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll `
  /r:System.Web.Extensions.dll /r:System.Management.dll `
  /r:'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\UIAutomationClient.dll' `
  /r:'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\UIAutomationTypes.dll' `
  /r:'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\WindowsBase.dll' `
  "/r:$dir\lhm\LibreHardwareMonitorLib.dll" `
  "$dir\src\Program.cs" "$dir\src\Extras.cs"

if ($LASTEXITCODE -ne 0) { throw "编译失败，退出码 $LASTEXITCODE" }

$item = Get-Item -LiteralPath "$dir\TempGuard.exe"
Write-Output "编译完成：$($item.FullName)  $($item.Length) bytes"
