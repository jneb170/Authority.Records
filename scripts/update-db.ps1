# Applies EF Core migrations for AppDbContext and AuthDbContext.
#
# Connection (see Shared.Infrastructure/Persistence/DesignTimeConfiguration.cs):
#   - default: DefaultConnection in Shared.Infrastructure/appsettings.json
#     (Windows integrated security against localhost; no committed password)
#   - Development: user secrets shared with Modules.Records.UI, e.g.
#       dotnet user-secrets set "ConnectionStrings:DefaultConnection" "<conn>" --project Modules.Records.UI
#   - any environment: $env:ConnectionStrings__DefaultConnection (highest precedence)
param(
    [string]$Environment = 'Development'
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$project = '.\Shared.Infrastructure\Shared.Infrastructure.csproj'

Push-Location $repoRoot
$previousEnvironment = $env:ASPNETCORE_ENVIRONMENT
try {
    $env:ASPNETCORE_ENVIRONMENT = $Environment

    Write-Host "Applying AppDbContext migrations ($Environment)..."
    dotnet ef database update `
        --project $project `
        --startup-project $project `
        --context AppDbContext

    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }

    Write-Host "Applying AuthDbContext migrations ($Environment)..."
    dotnet ef database update `
        --project $project `
        --startup-project $project `
        --context AuthDbContext

    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }

    Write-Host "Database migrations applied successfully."
}
finally {
    $env:ASPNETCORE_ENVIRONMENT = $previousEnvironment
    Pop-Location
}
