$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $root 'Builds\Previews\0.3'
$options = @('-c','Release','-r','win-x64','--self-contained','true','-p:PublishSingleFile=true','-p:EnableCompressionInSingleFile=true','-p:IncludeAllContentForSelfExtract=true','-p:DebugType=None','-o',$out)
dotnet publish (Join-Path $root 'keenetic-client.csproj') @options
if ($LASTEXITCODE) {throw 'Client build failed'}
dotnet publish (Join-Path $PSScriptRoot 'Setup.csproj') @options
if ($LASTEXITCODE) {throw 'Setup build failed'}
