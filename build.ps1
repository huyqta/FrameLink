# Build FrameLink trên Windows 10/11.
# Yêu cầu: .NET 8 SDK (winget install Microsoft.DotNet.SDK.8)
# Dùng:   .\build.ps1            → test + publish vào .\publish\FrameLink-win-x64
#         .\build.ps1 -Run       → chạy app ngay (Debug)
#         .\build.ps1 -Arch arm64
param([switch]$Run, [ValidateSet('x64','arm64')][string]$Arch = 'x64')
$ErrorActionPreference = 'Stop'
$platform = if ($Arch -eq 'arm64') { 'ARM64' } else { 'x64' }

if ($Run) {
    dotnet run --project src/FrameLink.App -p:Platform=$platform
    exit $LASTEXITCODE
}

dotnet test tests/FrameLink.Core.Tests -c Release
$out = "publish/FrameLink-win-$Arch"
dotnet publish src/FrameLink.App -c Release -r "win-$Arch" -p:Platform=$platform --self-contained -o $out
dotnet publish src/FrameLink.Cli -c Release -r "win-$Arch" --self-contained -p:PublishSingleFile=true -o "$out\cli"   # thư mục riêng: tránh trùng tên với FrameLink.exe
Write-Host "Xong: $out\FrameLink.exe (app) và $out\cli\framelink.exe (CLI)"
