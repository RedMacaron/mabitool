# 배포판(dist\MabiTool.zip)을 만든다. 실행 중인 MabiTool은 건드리지 않는다.
# 설치된 것을 바꾸려면 도구의 설정 → 파일로 업데이트에서 이 zip을 고른다.
param([string]$Version)
$ErrorActionPreference = 'Stop'
$dist = Join-Path $PSScriptRoot 'dist'
$build = Join-Path $PSScriptRoot 'src\MabiTool\obj\portable\MabiTool'
$zip = Join-Path $dist 'MabiTool.zip'

if (Test-Path $build) { Remove-Item $build -Recurse -Force }
$options = @('-p:PublishProfile=Portable', '-o', $build)
if ($Version) { $options += "-p:Version=$Version" }
dotnet publish (Join-Path $PSScriptRoot 'src\MabiTool') @options
if ($LASTEXITCODE -ne 0) { throw '빌드에 실패했습니다.' }
Copy-Item (Join-Path $PSScriptRoot 'packaging\*') $build
New-Item -ItemType Directory -Force $dist | Out-Null
Compress-Archive -Path $build -DestinationPath $zip -Force
Get-Item $zip
