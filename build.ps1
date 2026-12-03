# Buduje jeden samodzielny plik publish\IotLockdown.exe (nie wymaga .NET na docelowym komputerze)
$ErrorActionPreference = 'Stop'
dotnet publish "$PSScriptRoot\src\IotLockdown\IotLockdown.csproj" -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none `
    -o "$PSScriptRoot\publish"
