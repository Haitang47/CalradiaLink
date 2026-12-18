# 编译卡拉迪亚联机助手（需要 VS 2022 的 Roslyn 编译器和 .NET Framework 4.7.1 引用程序集）
param([switch]$Test)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc = "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\Roslyn\csc.exe"
$ref = "C:\Program Files (x86)\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.7.1"
$refs = @('mscorlib','System','System.Core','System.Xml','System.Xml.Linq','System.Drawing','System.Windows.Forms',
          'System.Web.Extensions','System.Runtime.Serialization','System.IO.Compression','System.IO.Compression.FileSystem','System.Management') |
        ForEach-Object { "/reference:$ref\$_.dll" }
$out = Join-Path $root 'dist'
New-Item -ItemType Directory -Force $out | Out-Null
$src = Get-ChildItem (Join-Path $root 'src') -Filter *.cs | ForEach-Object FullName
$common = @('/nologo','/noconfig','/nostdlib+','/langversion:latest','/codepage:65001','/optimize+','/warn:4','/nowarn:1591') + $refs
$icon = @(); if (Test-Path "$root\assets\app.ico") { $icon = @("/win32icon:$root\assets\app.ico") }
& $csc @common /target:winexe "/win32manifest:$root\app.manifest" @icon "/out:$out\CalradiaLink.exe" @src
if ($LASTEXITCODE -ne 0) { throw "编译失败" }
if ($Test) {
  $testOut = Join-Path $root 'testbin'
  New-Item -ItemType Directory -Force $testOut | Out-Null
  $tsrc = $src | Where-Object { $_ -notmatch '\\Program\.cs$' }
  & $csc @common /target:exe "/win32manifest:$root\app.manifest" "/out:$testOut\Harness.exe" @tsrc (Join-Path $root 'tests\Harness.cs') (Join-Path $root 'companion\LocalRejoin.cs')
  if ($LASTEXITCODE -ne 0) { throw "测试程序编译失败" }
}
Write-Host "OK -> $out\CalradiaLink.exe"
