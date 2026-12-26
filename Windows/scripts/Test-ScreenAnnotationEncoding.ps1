# Builds only the production encoder and domain model; no WinUI application is started.
$ErrorActionPreference = 'Stop'
$windowsRoot = Split-Path $PSScriptRoot
$target = Join-Path $windowsRoot '.build/annotation-validation'
New-Item -ItemType Directory -Force -Path $target | Out-Null
$encoder = [Security.SecurityElement]::Escape((Join-Path $windowsRoot 'src/ExcalidrawZ.App/ScreenAnnotationImageEncoder.cs'))
$publisher = [Security.SecurityElement]::Escape((Join-Path $windowsRoot 'src/ExcalidrawZ.App/RetainedClipboardPublisher.cs'))
$retry = [Security.SecurityElement]::Escape((Join-Path $windowsRoot 'src/ExcalidrawZ.Canvas/Clipboard/ClipboardWriteRetry.cs'))
$domain = [Security.SecurityElement]::Escape((Join-Path $windowsRoot 'src/ExcalidrawZ.Domain/ExcalidrawZ.Domain.csproj'))
$runner = [Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'Test-ScreenAnnotationEncoding.cs'))
$project = Join-Path $target 'AnnotationEncoding.csproj'
[IO.File]::WriteAllText($project, @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0-windows10.0.26100.0</TargetFramework>
    <SupportedOSPlatformVersion>10.0.22000.0</SupportedOSPlatformVersion>
    <RuntimeIdentifier>win-x64</RuntimeIdentifier>
    <Platform>x64</Platform><OutputType>Exe</OutputType>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="$encoder" /><Compile Include="$runner" />
    <Compile Include="$publisher" /><Compile Include="$retry" />
    <ProjectReference Include="$domain" />
  </ItemGroup>
</Project>
"@)
$config = Join-Path $target 'NuGet.Config'
[IO.File]::WriteAllText($config, '<configuration><packageSources><clear /></packageSources></configuration>')
dotnet restore $project --configfile $config --verbosity quiet
if ($LASTEXITCODE -ne 0) { throw 'Could not restore the native encoder runner from the installed SDK cache.' }
$fixture = Join-Path $target 'canvas-snapshot.json'
dotnet run --project $project --no-restore --verbosity quiet -- $fixture
if ($LASTEXITCODE -ne 0) { throw 'Native annotation encoding failed.' }
