[CmdletBinding(PositionalBinding = $false)]
param(
    [ValidateSet('net11.0', 'net10.0')]
    [string] $Framework = 'net11.0',
    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]] $ProbeArguments,
    # Enable pipeline binding; $input below retains every line until invocation.
    [Parameter(ValueFromPipeline = $true)]
    [AllowEmptyString()]
    [string] $InputText
)

$ErrorActionPreference = "Stop"
$PSNativeCommandUseErrorActionPreference = $false

$toolRoot = $PSScriptRoot
$project = Join-Path $toolRoot "LythonProbe.csproj"
$configuration = "Debug"
$dll = Join-Path $toolRoot "bin/$configuration/$Framework/LythonProbe.dll"
$repoRoot = [System.IO.Path]::GetFullPath((Join-Path $toolRoot "../.."))
Push-Location -LiteralPath $repoRoot
try {
    $buildOutput = & dotnet build $project -c $configuration -f $Framework --nologo --verbosity quiet 2>&1
    $buildExitCode = $LASTEXITCODE
}
finally {
    Pop-Location
}
if ($buildExitCode -ne 0) {
    $buildOutput | Write-Error -ErrorAction Continue
    exit $buildExitCode
}

if ($MyInvocation.ExpectingInput) {
    $local:OutputEncoding = [Text.UTF8Encoding]::new($false)
    @($input) -join [Environment]::NewLine | & dotnet $dll @ProbeArguments
}
else {
    & dotnet $dll @ProbeArguments
}
exit $LASTEXITCODE
