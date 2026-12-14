[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [string]$OutputDir = "$PSScriptRoot\..\dist\windows"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$RepoRoot = Resolve-Path "$PSScriptRoot\.."
$CppBuildDir = Join-Path $RepoRoot "build-win-x64"
$StageDir = Join-Path $OutputDir "stage"

New-Item -ItemType Directory -Force -Path $CppBuildDir, $StageDir | Out-Null

# 1. Build C++ VSS + SHA-256 Delta Engine
cmake -S $RepoRoot -B $CppBuildDir -A x64
cmake --build $CppBuildDir --config $Configuration

$NativeExe = Join-Path $CppBuildDir "$Configuration\vss_delta_engine.exe"
if (-not (Test-Path $NativeExe)) {
    throw "Native binary not found at $NativeExe"
}
Copy-Item -Path $NativeExe -Destination (Join-Path $StageDir "vss_delta_engine.exe") -Force

# 2. Publish .NET 8 Service
$DotnetProject = Join-Path $RepoRoot "dotnet\src\BackupAgent.Service\BackupAgent.Service.csproj"
dotnet publish $DotnetProject -c $Configuration -r win-x64 --self-contained true -o (Join-Path $StageDir "service")

# 3. Generate WiX v4 XML and build MSI if WiX toolset is available
$WxsPath = Join-Path $OutputDir "VssDeltaBackupAgent.wxs"
$MsiPath = Join-Path $OutputDir "VssDeltaBackupAgent-x64.msi"

$WxsContent = @"
<Wix xmlns="http://wixtoolset.org/schemas/v4/wxs">
  <Package Name="VSS Delta Backup Agent"
           Manufacturer="Systems Data Protection"
           Version="1.0.0.0"
           UpgradeCode="8A2B7D9E-3C41-4A88-9F10-65B2D4E11C09">
    <MajorUpgrade DowngradeErrorMessage="A newer version of VSS Delta Backup Agent is already installed." />
    <StandardDirectory Id="ProgramFiles64Folder">
      <Directory Id="INSTALLFOLDER" Name="VssDeltaBackupAgent" />
    </StandardDirectory>
    <Feature Id="MainFeature" Title="VSS Delta Backup Agent" Level="1">
      <ComponentGroupRef Id="AgentFiles" />
    </Feature>
    <ComponentGroup Id="AgentFiles" Directory="INSTALLFOLDER">
      <Component Id="NativeEngineExe">
        <File Source="$StageDir\vss_delta_engine.exe" />
      </Component>
      <Component Id="ServiceExe">
        <File Source="$StageDir\service\BackupAgent.Service.exe" />
      </Component>
    </ComponentGroup>
  </Package>
</Wix>
"@

Set-Content -Path $WxsPath -Value $WxsContent -Encoding UTF8

if (Get-Command wix -ErrorAction SilentlyContinue) {
    wix build $WxsPath -arch x64 -o $MsiPath
    Write-Host "Built MSI package: $MsiPath" -ForegroundColor Green
} else {
    Write-Warning "WiX CLI not found in PATH; staged files at: $StageDir and generated manifest: $WxsPath"
}