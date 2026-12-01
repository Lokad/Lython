$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))

Push-Location -LiteralPath $repoRoot
try {
    dotnet pack (Join-Path $repoRoot 'src/Lokad.Lython/Lokad.Lython.csproj') -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Release core pack failed.' }
}
finally {
    Pop-Location
}
