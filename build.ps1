$ErrorActionPreference = 'Stop'
$taskRoot = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$release = Join-Path $taskRoot 'outputs\inZOI Access'
$compiler = 'C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe'
$references = @('/nologo','/platform:x86','/reference:System.Windows.Forms.dll','/reference:System.Drawing.dll','/reference:System.Net.Http.dll','/reference:System.Web.Extensions.dll','/reference:C:\Windows\Microsoft.NET\assembly\GAC_MSIL\System.Speech\v4.0_4.0.0.0__31bf3856ad364e35\System.Speech.dll')
& $compiler @references /target:winexe ('/out:' + (Join-Path $release 'inZOI Access.exe')) (Join-Path $PSScriptRoot 'Access.cs')
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
& $compiler @references /target:exe /main:Tests ('/out:' + (Join-Path $PSScriptRoot 'Tests.exe')) (Join-Path $PSScriptRoot 'Access.cs') (Join-Path $PSScriptRoot 'Tests.cs')
if ($LASTEXITCODE -ne 0) { throw 'Test build failed' }
& (Join-Path $PSScriptRoot 'Tests.exe')
if ($LASTEXITCODE -ne 0) { throw 'Offline tests failed' }
