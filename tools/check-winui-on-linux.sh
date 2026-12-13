#!/bin/sh
# Chỉ dành cho phát triển: kiểm tra biên dịch C# của app WinUI 3 trên Linux/macOS.
# App dựng UI bằng C# (không .xaml) nên không cần XAML compiler; bỏ qua bước PRI/self-contained chỉ chạy được trên Windows.
# Không tạo ra bản chạy được: build thật phải làm trên Windows (build.ps1) hoặc GitHub Actions.
set -e
cd "$(dirname "$0")/.."
dotnet build src/FrameLink.App -p:EnableWindowsTargeting=true -p:Platform=x64 \
  -p:WindowsAppSDKSelfContained=false -p:AppxGeneratePriEnabled=false "$@"
