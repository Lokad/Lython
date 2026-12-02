$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$packageDirectory = Join-Path $repoRoot 'artifacts/nuget'
$project = Join-Path $repoRoot 'src/Lokad.Lython/Lokad.Lython.csproj'
[xml] $projectXml = Get-Content -Raw -LiteralPath $project -Encoding utf8
$version = [string] ($projectXml.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1)
$commit = (git -C $repoRoot rev-parse HEAD).Trim()
$frameworks = @('net11.0', 'net10.0')

Add-Type -AssemblyName System.Reflection.Metadata

function Read-EntryMemory([IO.Compression.ZipArchiveEntry] $entry) {
    $memory = [IO.MemoryStream]::new()
    try {
        $stream = $entry.Open()
        try { $stream.CopyTo($memory) } finally { $stream.Dispose() }
        $memory.Position = 0
        return $memory
    } catch { $memory.Dispose(); throw }
}

function Assert-PackageSymbol($library, $symbol, [string] $framework) {
    if ($null -eq $symbol) { throw "Symbol package is missing the $framework portable PDB." }
    $image = Read-EntryMemory $library
    try {
        $reader = [Reflection.PortableExecutable.PEReader]::new($image, [Reflection.PortableExecutable.PEStreamOptions]::LeaveOpen)
        try {
            $codeView = @($reader.ReadDebugDirectory() | Where-Object IsPortableCodeView)
            if ($codeView.Count -ne 1) { throw "Expected one portable PDB reference in the $framework DLL." }
            $reference = $reader.ReadCodeViewDebugDirectoryData($codeView[0])
            $expectedId = [Reflection.Metadata.BlobContentId]::new($reference.Guid, $codeView[0].Stamp)
        } finally { $reader.Dispose() }
    } finally { $image.Dispose() }

    $metadata = Read-EntryMemory $symbol
    try {
        $provider = [Reflection.Metadata.MetadataReaderProvider]::FromPortablePdbStream(
            $metadata, [Reflection.Metadata.MetadataStreamOptions]::LeaveOpen)
        try {
            $header = $provider.GetMetadataReader().DebugMetadataHeader
            if ($null -eq $header) { throw 'Debug metadata header is missing.' }
            $actualId = [Reflection.Metadata.BlobContentId]::new($header.Id)
        } finally { $provider.Dispose() }
    } catch {
        throw "Symbol package contains an invalid $framework portable PDB. $($_.Exception.Message)"
    } finally { $metadata.Dispose() }
    if (-not $actualId.Equals($expectedId)) { throw "Symbol package PDB does not match the $framework DLL." }
}

& (Join-Path $repoRoot 'tools/pack.ps1')
$package = Join-Path $packageDirectory "Lokad.Lython.$version.nupkg"
$symbols = Join-Path $packageDirectory "Lokad.Lython.$version.snupkg"
$packageDigest = (Get-FileHash -LiteralPath $package -Algorithm SHA512).Hash
$archive = [IO.Compression.ZipFile]::OpenRead($package)
try {
    $entryNames = @($archive.Entries.FullName)
    $guides = @('README.md', 'CHANGELOG.md', 'docs/COMPATIBILITY.md', 'docs/MODULES.md', 'docs/RUNTIME.md', 'docs/BENCHMARKS.md')
    $documentation = $guides + @('LICENSE.txt', 'THIRD_PARTY_NOTICES.md')
    foreach ($required in @($frameworks | ForEach-Object { "lib/$_/Lokad.Lython.dll" }) + $documentation + @('icon.png')) {
        if ($required -cnotin $entryNames) { throw "Package is missing $required." }
    }
    $extraDocumentation = @($entryNames | Where-Object { $_ -match '\.(md|txt)$' -and $_ -cnotin $documentation })
    if ($extraDocumentation.Count -ne 0) { throw "Package contains unexpected documentation: $($extraDocumentation -join ', ')." }
    foreach ($guide in $guides) {
        $guideReader = [IO.StreamReader]::new($archive.GetEntry($guide).Open())
        try { $packaged = $guideReader.ReadToEnd() } finally { $guideReader.Dispose() }
        $source = Join-Path $repoRoot $guide
        $sourceText = [IO.File]::ReadAllText($source, [Text.Encoding]::UTF8)
        $expected = [regex]::Replace($sourceText, '\]\((?!#|[a-zA-Z][a-zA-Z0-9+.-]*:)([^)\s]+)\)', {
            param($match)
            $path, $anchor = $match.Groups[1].Value.Split('#', 2)
            $target = Get-Item -LiteralPath (Join-Path (Split-Path -Parent $source) $path)
            $repoPath = [IO.Path]::GetRelativePath($repoRoot, $target.FullName).Replace('\', '/')
            $kind = if ($target.PSIsContainer) { 'tree' } else { 'blob' }
            $suffix = if ($null -ne $anchor) { "#$anchor" } else { '' }
            "](https://github.com/Lokad/Lython/$kind/$commit/$repoPath$suffix)"
        })
        if ($packaged -cne $expected) { throw "Packaged $guide differs from its source beyond revision-pinned links." }
    }
    $noticeReader = [IO.StreamReader]::new($archive.GetEntry('THIRD_PARTY_NOTICES.md').Open())
    try { $notices = $noticeReader.ReadToEnd() } finally { $noticeReader.Dispose() }
    foreach ($licenseSection in @('PYTHON SOFTWARE FOUNDATION LICENSE VERSION 2', 'BEOPEN.COM LICENSE AGREEMENT FOR PYTHON 2.0', 'CNRI LICENSE AGREEMENT FOR PYTHON 1.6.1', 'CWI LICENSE AGREEMENT FOR PYTHON 0.9.0 THROUGH 1.2')) {
        if (-not $notices.Contains($licenseSection)) { throw "Package third-party notices omit $licenseSection." }
    }
    $reader = [IO.StreamReader]::new($archive.GetEntry('Lokad.Lython.nuspec').Open())
    try { [xml] $nuspec = $reader.ReadToEnd() } finally { $reader.Dispose() }
    if ($nuspec.package.metadata.version -ne $version) { throw 'Package version mismatch.' }
    if ($nuspec.package.metadata.repository.commit -ne $commit) { throw 'Package repository commit mismatch.' }
    $groups = @($nuspec.package.metadata.dependencies.group)
    if ($groups.Count -ne $frameworks.Count) { throw 'Unexpected dependency groups.' }
    foreach ($framework in $frameworks) {
        $group = @($groups | Where-Object targetFramework -eq $framework)
        if ($group.Count -ne 1 -or (@($group.dependency.id) -join ',') -ne '') { throw "Unexpected $framework core package dependencies." }
    }
    if (@($entryNames | Where-Object { $_ -like 'lib/*/*.dll' }).Count -ne $frameworks.Count) { throw 'Unexpected package assemblies.' }
    $symbolArchive = [IO.Compression.ZipFile]::OpenRead($symbols)
    try {
        foreach ($framework in $frameworks) {
            $library = $archive.GetEntry("lib/$framework/Lokad.Lython.dll")
            $symbol = $symbolArchive.GetEntry("lib/$framework/Lokad.Lython.pdb")
            Assert-PackageSymbol $library $symbol $framework
        }
    } finally { $symbolArchive.Dispose() }
} finally { $archive.Dispose() }

# Keep the consumer outside the checkout, with its own sources, project,
# NuGet configuration and package cache. Restore the exact local artifact.
$consumerRoot = Join-Path ([IO.Path]::GetTempPath()) ('lython-package-' + [guid]::NewGuid().ToString('N'))
foreach ($framework in $frameworks) {
$consumer = Join-Path $consumerRoot $framework
[IO.Directory]::CreateDirectory($consumer) | Out-Null
$feed = [Security.SecurityElement]::Escape($packageDirectory)
@"
<configuration>
  <packageSources><clear /><add key="candidate" value="$feed" /><add key="nuget.org" value="https://api.nuget.org/v3/index.json" /></packageSources>
  <packageSourceMapping><packageSource key="candidate"><package pattern="Lokad.Lython" /></packageSource><packageSource key="nuget.org"><package pattern="*" /></packageSource></packageSourceMapping>
</configuration>
"@ | Set-Content -LiteralPath (Join-Path $consumer 'NuGet.Config') -Encoding utf8
@"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>$framework</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><TreatWarningsAsErrors>true</TreatWarningsAsErrors><ImportDirectoryBuildProps>false</ImportDirectoryBuildProps><ImportDirectoryBuildTargets>false</ImportDirectoryBuildTargets><ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally></PropertyGroup>
  <ItemGroup><PackageReference Include="Lokad.Lython" Version="$version" /></ItemGroup>
</Project>
"@ | Set-Content -LiteralPath (Join-Path $consumer 'Consumer.csproj') -Encoding utf8
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Program.cs') -Destination (Join-Path $consumer 'Program.cs')
$consumerProject = Join-Path $consumer 'Consumer.csproj'
$cache = Join-Path $consumer 'packages'
Push-Location -LiteralPath $repoRoot
try {
    dotnet restore $consumerProject --configfile (Join-Path $consumer 'NuGet.Config') --packages $cache --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Isolated package restore failed.' }
    $restoredPackage = Join-Path $cache "lokad.lython/$version/lokad.lython.$version.nupkg"
    if ($packageDigest -ne (Get-FileHash -LiteralPath $restoredPackage -Algorithm SHA512).Hash) { throw 'Restored package hash mismatch.' }
    dotnet run --project $consumerProject -c Release --no-restore -- $version $framework
    if ($LASTEXITCODE -ne 0) { throw 'Isolated package consumer failed.' }
}
finally {
    Pop-Location
}
$deps = Get-Content -Raw -LiteralPath (Join-Path $consumer "bin/Release/$framework/Consumer.deps.json")
if ($deps.Contains('Utf8Regex') -or $deps.Contains('Lokad.Parsing') -or $deps.Contains('JetBrains.Annotations')) { throw 'Core consumer still has a removed runtime dependency edge.' }
if (@(Get-ChildItem -LiteralPath (Join-Path $consumer "bin/Release/$framework") -Filter '*Utf8Regex*').Count -ne 0) { throw 'Core consumer contains a regex assembly.' }
Write-Host "Verified $framework package $package (SHA512 $packageDigest). Consumer: $consumer"
}
if ($packageDigest -ne (Get-FileHash -LiteralPath $package -Algorithm SHA512).Hash) { throw 'Candidate package changed during consumer verification.' }
