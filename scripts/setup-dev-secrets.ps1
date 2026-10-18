# Sets up the HealthTrack development secrets for the current user and machine.
# Run once from the repository folder: .\scripts\setup-dev-secrets.ps1
# Only sets a key when it is missing; prints "set" or "already set", never a value.

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot '..\HealthTrack.csproj'

# Reads the secrets store file directly so values are never printed.
function Test-SecretPresent([string] $key) {
    $csproj = [xml](Get-Content $project -Raw)
    $id = $csproj.Project.PropertyGroup.UserSecretsId | Where-Object { $_ } | Select-Object -First 1
    if (-not $id) { return $false }
    $path = Join-Path $env:APPDATA "Microsoft\UserSecrets\$id\secrets.json"
    if (-not (Test-Path $path)) { return $false }
    $json = Get-Content $path -Raw | ConvertFrom-Json
    return -not [string]::IsNullOrWhiteSpace($json.$key)
}

# Stores a secret without echoing it.
function Set-Secret([string] $key, [string] $value) {
    dotnet user-secrets set $key $value --project $project | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Failed to set $key" }
}

if (-not (Select-String -Path $project -Pattern '<UserSecretsId>' -Quiet)) {
    dotnet user-secrets init --project $project | Out-Null
}

$connKey = 'ConnectionStrings:DefaultConnection'
if (Test-SecretPresent $connKey) {
    "${connKey}: already set"
} else {
    Set-Secret $connKey 'Server=(localdb)\MSSQLLocalDB;Database=HealthTrack;Trusted_Connection=True;MultipleActiveResultSets=true;TrustServerCertificate=True'
    "${connKey}: set"
}

$encKey = 'Encryption:Key'
if (Test-SecretPresent $encKey) {
    "${encKey}: already set"
} else {
    $bytes = New-Object byte[] 32
    $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
    $rng.GetBytes($bytes)
    $rng.Dispose()
    Set-Secret $encKey ([Convert]::ToBase64String($bytes))
    "${encKey}: set"
}
