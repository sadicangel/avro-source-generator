param(
  [string]$OutputDirectory = (Join-Path ([System.IO.Path]::GetTempPath()) ('avro-docs-' + [guid]::NewGuid().ToString('N'))),
  [string]$PackageDirectory,
  [string]$PackageVersion,
  [string]$Guide = 'All'
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$versions = Get-Content -LiteralPath (Join-Path $repositoryRoot 'docs/_data/versions.json') -Raw | ConvertFrom-Json
$stable = $versions | Where-Object channel -EQ 'Stable' | Select-Object -First 1
$tip = $versions | Where-Object id -EQ 'preview' | Select-Object -First 1
if (!$tip) {
  $tip = if (Test-Path -LiteralPath (Join-Path $repositoryRoot 'docs/versions/preview/_includes/examples')) {
    [pscustomobject]@{
      id = 'preview'
      label = 'Tip'
      package_version = $stable.package_version
      missing_reference_diagnostic = $stable.missing_reference_diagnostic
    }
  } else { $stable }
}
$selectedGuides = @(switch ($Guide) {
  'All' { $versions }
  'Stable' { $stable }
  'Tip' { $tip }
  default { $versions | Where-Object id -EQ $Guide }
})
if (!$selectedGuides) { throw "Unknown documentation guide: $Guide." }

$candidate = if ($Guide -eq 'Tip') { $tip } else { $stable }
if ($PackageVersion) {
  if ($Guide -ne 'Tip' -or !$PackageDirectory) { throw 'Specify a package version with -Guide Tip and -PackageDirectory.' }
  $candidate.package_version = $PackageVersion
}

if ($PackageDirectory) {
  if ($candidate.id -notin $selectedGuides.id) { throw 'The selected guides do not include the local candidate.' }
  $PackageDirectory = (Resolve-Path -LiteralPath $PackageDirectory).Path
  $archiveVersion = ($candidate.package_version -split '\+', 2)[0]
  foreach ($id in 'AvroSourceGenerator', 'AvroSourceGenerator.Cli') {
    $package = Join-Path $PackageDirectory "$id.$archiveVersion.nupkg"
    if (!(Test-Path -LiteralPath $package -PathType Leaf)) { throw "Missing candidate package $package." }
  }
}
$sdk = dotnet --list-sdks | ForEach-Object { ($_ -split ' ')[0] } |
  Where-Object { $_ -match '^10\.0\.\d+$' } |
  Sort-Object { [version]$_ } -Descending | Select-Object -First 1
if (!$sdk) { throw 'Install a .NET 10 SDK to validate the documented examples.' }

$outputRoot = [System.IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $outputRoot) { throw "Output directory already exists: $outputRoot" }
New-Item -ItemType Directory -Path $outputRoot | Out-Null

function New-Consumer($Name, $Library, $Packages, $Schemas, $Resolution = 'Strict') {
  $directory = Join-Path (Join-Path $outputRoot $version.id) $Name
  New-Item -ItemType Directory -Path (Join-Path $directory 'schemas') -Force | Out-Null
  $references = "<PackageReference Include=`"AvroSourceGenerator`" Version=`"[$($version.package_version)]`" PrivateAssets=`"all`" ExcludeAssets=`"runtime`" />"
  foreach ($package in $Packages.GetEnumerator()) {
    $references += "<PackageReference Include=`"$($package.Key)`" Version=`"$($package.Value)`" />"
  }
  @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <AvroSourceGeneratorAvroLibrary>$Library</AvroSourceGeneratorAvroLibrary>
    <AvroSourceGeneratorReferenceResolution>$Resolution</AvroSourceGeneratorReferenceResolution>
  </PropertyGroup>
  <ItemGroup>
    $references
    <AdditionalFiles Include="schemas/*.avsc;schemas/*.avpr" />
  </ItemGroup>
</Project>
"@ | Set-Content -LiteralPath (Join-Path $directory 'Consumer.csproj') -Encoding utf8
  foreach ($schema in $Schemas) {
    Copy-Item -LiteralPath (Join-Path $examples $schema) -Destination (Join-Path $directory 'schemas')
  }
  # Do not inherit the checkout's frameworks, compiler references, or test runner.
  '<Project />' | Set-Content -LiteralPath (Join-Path $directory 'Directory.Build.props') -Encoding utf8
  '<Project />' | Set-Content -LiteralPath (Join-Path $directory 'Directory.Build.targets') -Encoding utf8
  '<Project><PropertyGroup><ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally></PropertyGroup></Project>' |
    Set-Content -LiteralPath (Join-Path $directory 'Directory.Packages.props') -Encoding utf8
  @{ sdk = @{ version = $sdk; rollForward = 'disable'; allowPrerelease = $false } } |
    ConvertTo-Json | Set-Content -LiteralPath (Join-Path $directory 'global.json') -Encoding utf8
  return $directory
}

function Invoke-Consumer($Directory, $ExpectedOutput, $ExpectedDiagnostic, [switch]$BuildOnly) {
  Push-Location $Directory
  try {
    Write-Host "Verifying $($version.label): $(Split-Path $Directory -Leaf) with package $($version.package_version) using SDK $sdk"
    $command = if ($BuildOnly) { 'build' } else { 'run' }
    $output = @(dotnet $command --configuration Release 2>&1 | ForEach-Object { "$_" })
    $result = $LASTEXITCODE
    $output | Set-Content -LiteralPath (Join-Path $Directory 'verification.log') -Encoding utf8
    if ($ExpectedDiagnostic) {
      if ($result -eq 0 -or ($output -join "`n") -notmatch $ExpectedDiagnostic) {
        $output | Write-Host
        throw "Expected failing build with $ExpectedDiagnostic."
      }
      Write-Host "Confirmed expected $ExpectedDiagnostic failure."
    }
    elseif ($result -ne 0 -or ($ExpectedOutput -and $output -notcontains $ExpectedOutput)) {
      $output | Write-Host
      throw "Consumer failed or produced unexpected output (exit $result)."
    }
    else { Write-Host 'Passed.' }
  }
  finally { Pop-Location }
}

function Invoke-ToolCommand([string[]]$Arguments) {
  $output = & dotnet @Arguments 2>&1
  if ($LASTEXITCODE -ne 0) {
    $output | Write-Host
    throw "CLI example failed: dotnet $($Arguments -join ' ')"
  }
  return $output
}

function Test-CliExample {
  $directory = Join-Path (Join-Path $outputRoot $version.id) 'Cli'
  New-Item -ItemType Directory -Path (Join-Path $directory 'Contracts'), (Join-Path $directory 'schemas') -Force | Out-Null
  Copy-Item -LiteralPath (Join-Path (Split-Path $directory) 'QuickStart/global.json') -Destination $directory
  Copy-Item -LiteralPath (Join-Path $examples 'user.avsc') -Destination (Join-Path $directory 'schemas')
  Copy-Item -LiteralPath (Join-Path $examples 'OrderPlaced.cs') -Destination (Join-Path $directory 'Contracts')
  Write-Host "Verifying $($version.label): installed CLI $($version.package_version) using SDK $sdk"
  Push-Location $directory
  try {
    Invoke-ToolCommand @('new', 'tool-manifest') | Out-Host
    Invoke-ToolCommand @('tool', 'install', '--local', 'AvroSourceGenerator.Cli', '--version', $version.package_version) | Out-Host
    $tool = @('tool', 'run', 'avro-sg', '--')
    $toolVersion = (Invoke-ToolCommand ($tool + '--version') | Out-String).Trim()
    if ($toolVersion -cne $version.package_version) { throw "Unexpected CLI version: $toolVersion." }

    $generate = $tool + @('cs', './schemas', '--output', './Generated', '--library', 'Apache')
    Invoke-ToolCommand $generate | Out-Host
    Invoke-ToolCommand ($generate + '--check') | Out-Host
    if (!(Test-Path -LiteralPath './Generated/example.User.Avro.g.cs')) { throw 'Missing generated C# model.' }

    foreach ($format in 'avsc', 'avdl') {
      $export = $tool + @($format, './Contracts/OrderPlaced.cs', '-o', './Exported')
      Invoke-ToolCommand $export | Out-Host
      Invoke-ToolCommand ($export + @('--type', 'Contracts.OrderPlaced', '--documentation', 'xml', '--check')) | Out-Host
      if (!(Test-Path -LiteralPath "./Exported/Contracts.OrderPlaced.$format")) { throw "Missing exported $format schema." }
    }
    Write-Host 'Passed.'
  }
  finally { Pop-Location }
}

function Test-Guide {
  $examples = Join-Path $repositoryRoot "docs/versions/$($version.id)/_includes/examples"
  $apache = @{ 'Apache.Avro' = '1.12.2' }
  $consumer = New-Consumer 'QuickStart' 'Apache' $apache @('user.avsc')
  Copy-Item -LiteralPath (Join-Path $examples 'Program.cs') -Destination (Join-Path $consumer 'Program.cs')
  Invoke-Consumer $consumer 'Ada <ada@example.com>'

  $consumer = New-Consumer 'ApacheKafka' 'Apache' (@{ 'Apache.Avro' = '1.12.2'; 'Confluent.SchemaRegistry.Serdes.Avro' = '2.15.1' }) @('user.avsc')
  Copy-Item -LiteralPath (Join-Path $examples 'ApacheKafka.cs') -Destination (Join-Path $consumer 'Program.cs')
  Invoke-Consumer $consumer -BuildOnly

  # Published guides retain their own examples, including the Chr integration in 0.7.x.
  if (Test-Path -LiteralPath (Join-Path $examples 'ChrKafka.cs')) {
    $consumer = New-Consumer 'ChrKafka' 'Chr' (@{ 'Chr.Avro.Confluent' = '10.13.1' }) @('user.avsc')
    Copy-Item -LiteralPath (Join-Path $examples 'ChrKafka.cs') -Destination (Join-Path $consumer 'Program.cs')
    Invoke-Consumer $consumer -BuildOnly
  }

  $program = 'var order = new example.Order { Customer = new example.Customer { Id = "42" } }; Console.WriteLine(order.Customer.Id);'
  $consumer = New-Consumer 'ProtocolInternalStrict' 'Apache' $apache @('standalone-protocol.avpr')
  $program | Set-Content -LiteralPath (Join-Path $consumer 'Program.cs') -Encoding utf8
  Invoke-Consumer $consumer '42'

  $consumer = New-Consumer 'ProtocolExternalStrict' 'Apache' $apache @('customer.avsc', 'external-protocol.avpr')
  $program | Set-Content -LiteralPath (Join-Path $consumer 'Program.cs') -Encoding utf8
  Invoke-Consumer $consumer -ExpectedDiagnostic $version.missing_reference_diagnostic -BuildOnly

  $consumer = New-Consumer 'ProtocolExternalDeferred' 'Apache' $apache @('customer.avsc', 'external-protocol.avpr') 'Deferred'
  $program | Set-Content -LiteralPath (Join-Path $consumer 'Program.cs') -Encoding utf8
  Invoke-Consumer $consumer '42'

  if (Test-Path -LiteralPath (Join-Path $examples 'OrderPlaced.cs')) { Test-CliExample }
}

$previousNugetPackages = $env:NUGET_PACKAGES
$previousDotnetHome = $env:DOTNET_CLI_HOME
try {
  foreach ($version in $selectedGuides) {
    if ($PackageDirectory -and $version.id -eq $candidate.id) {
      $candidateRoot = Join-Path $outputRoot $version.id
      New-Item -ItemType Directory -Path $candidateRoot | Out-Null
      $env:NUGET_PACKAGES = Join-Path $candidateRoot 'packages'
      $env:DOTNET_CLI_HOME = Join-Path $candidateRoot 'dotnet-home'
      $source = [Security.SecurityElement]::Escape($PackageDirectory)
      @"
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="candidate" value="$source" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="candidate"><package pattern="AvroSourceGenerator" /><package pattern="AvroSourceGenerator.Cli" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
"@ | Set-Content -LiteralPath (Join-Path $candidateRoot 'NuGet.Config') -Encoding utf8
    }
    else {
      $env:NUGET_PACKAGES = $previousNugetPackages
      $env:DOTNET_CLI_HOME = $previousDotnetHome
    }
    Test-Guide
  }
}
finally {
  $env:NUGET_PACKAGES = $previousNugetPackages
  $env:DOTNET_CLI_HOME = $previousDotnetHome
}
Write-Host "All documented consumers passed. Kafka examples compiled; running them requires Kafka and Schema Registry. Consumers retained at $outputRoot"
