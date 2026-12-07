# Builds the portable single-file exe into .\dist\WTU.exe
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
dotnet publish "$root\src\WTU\WTU.csproj" -c Release -o "$root\dist" --nologo
Remove-Item "$root\dist\*.pdb", "$root\dist\*.lib" -ErrorAction SilentlyContinue  # .lib = ONNX import libs, not needed at runtime
Get-Item "$root\dist\WTU.exe" | Select-Object FullName, @{n='MB';e={[math]::Round($_.Length/1MB,1)}}
