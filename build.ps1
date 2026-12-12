# BetterLight build script. Based on Dio's original GorillaLighting mod; full credit to Dio.
param(
    [string]$GameDir = "${env:ProgramFiles(x86)}\Steam\steamapps\common\Gorilla Tag",
    [string]$UnityEditor = "$env:ProgramFiles\Unity\Hub\Editor\6000.2.9f1\Editor\Unity.exe"
)
$ErrorActionPreference = 'Stop'
$out = Join-Path $PSScriptRoot 'dist'
$project = Join-Path $PSScriptRoot 'ShaderProject'
$log = Join-Path $out 'shader-build.log'
New-Item -ItemType Directory -Force $out | Out-Null
dotnet build "$PSScriptRoot\src" -c Release "-p:GameDir=$GameDir"
if ($LASTEXITCODE) { throw 'Plugin compilation failed.' }
$unity = Start-Process -FilePath $UnityEditor -ArgumentList "-batchmode -quit -projectPath `"$project`" -buildTarget Win64 -executeMethod BuildShader.Run -logFile `"$log`"" -WindowStyle Hidden -Wait -PassThru
if ($unity.ExitCode -ne 0) { throw "Shader build failed. See $log" }
$plugin = Join-Path $out 'BetterLight'
New-Item -ItemType Directory -Force $plugin | Out-Null
Copy-Item "$PSScriptRoot\src\bin\Release\netstandard2.1\BetterLight.dll","$out\betterlight.fx" $plugin -Force
Compress-Archive -Path $plugin -DestinationPath "$out\BetterLight.zip" -Force
Write-Output "$out\BetterLight.zip"
