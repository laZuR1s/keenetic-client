$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'keenetic-client.csproj'
$setup = Join-Path $PSScriptRoot 'Setup.csproj'
$version = ([xml](Get-Content -Raw $project)).Project.PropertyGroup.Version
if (!$version -or $version -ne ([xml](Get-Content -Raw $setup)).Project.PropertyGroup.Version) { throw 'Version mismatch' }
$out = Join-Path $root "Builds\Releases\$version"
if (Test-Path $out) { $out = Join-Path $root "Builds\Releases\$version-$(Get-Date -Format yyyyMMdd-HHmmss-fff)" }
$payload = Join-Path $out 'keenetic-client.exe'
$options = @('-c','Release','-r','win-x64','--self-contained','true','-p:PublishSingleFile=true','-p:EnableCompressionInSingleFile=true','-p:IncludeAllContentForSelfExtract=true','-p:DebugType=None','-o',$out)
dotnet publish $project @options
if ($LASTEXITCODE) {throw 'Client build failed'}
dotnet publish $setup @options "-p:Payload=$payload"
if ($LASTEXITCODE) {throw 'Setup build failed'}
$files = @($payload,(Join-Path $out 'keenetic-client-setup.exe'))
foreach ($file in $files) {
    if ((Get-Item $file).VersionInfo.FileVersion -ne "$version.0") { throw "Unexpected version of $file" }
}
Get-FileHash -Algorithm SHA256 -LiteralPath $files
