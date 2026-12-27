# Runs a full local SonarQube analysis. Start the server first with
# scripts/Start-SonarServer.ps1.
#
# Ensure script runs from its directory root
$projectRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
Push-Location $projectRoot

try {
    # The repo pins dotnet-sonarscanner in dotnet-tools.json.
    $scannerInstalled = dotnet tool list | Select-String -SimpleMatch "dotnet-sonarscanner"
    if (-not $scannerInstalled) {
        Write-Host "Installing dotnet-sonarscanner..."
        dotnet tool install dotnet-sonarscanner --local
        if ($LASTEXITCODE -ne 0) {
            throw "Failed to install dotnet-sonarscanner."
        }
    }

    # Load the Sonar token
    $tokenPath = ".sonar_token"
    if (-not (Test-Path $tokenPath)) {
        throw "SonarQube token file not found at $tokenPath. Run scripts/Start-SonarServer.ps1 first."
    }

    $token = (Get-Content -Raw -Path $tokenPath).Trim()

    # Stale coverage can reference lines that no longer exist and make the import fail.
    if (Test-Path "TestResults") {
        Get-ChildItem -Path "TestResults" -Filter "*.trx" -File -Recurse | Remove-Item -Force
        Get-ChildItem -Path "TestResults" -Filter "coverage.opencover.xml" -File -Recurse | Remove-Item -Force
    }

    Write-Host "Starting SonarQube Scanner..."
    dotnet tool run dotnet-sonarscanner begin `
        /k:"Habitinator" `
        /d:sonar.token="$token" `
        /d:sonar.host.url="http://localhost:9900" `
        /d:sonar.cs.vstest.reportsPaths="TestResults/*.trx" `
        /d:sonar.cs.opencover.reportsPaths="**/coverage.opencover.xml" `
        /d:sonar.cpd.exclusions="src/App.MAUI/**/*.cs"
    if ($LASTEXITCODE -ne 0) {
        throw "SonarQube Scanner begin failed."
    }

    Write-Host "Compiling Habitinator with analysis hooks..."
    dotnet build Habitinator.CI.slnf --configuration Debug --no-incremental --no-restore -m:4 -p:EnableSonarAnalyzer=true
    if ($LASTEXITCODE -ne 0) {
        throw "Build failed. The analysis was not uploaded."
    }

    Write-Host "Running tests with coverage collection..."
    $testProjects = @(
        "tests/App.Shared.Tests/App.Shared.Tests.csproj",
        "tests/App.Shared.RCL.Tests/App.Shared.RCL.Tests.csproj",
        "tests/App.LocalBoard.Tests/App.LocalBoard.Tests.csproj",
        "tests/App.Web.IntegrationTests/App.Web.IntegrationTests.csproj"
    )
    $failedTests = @()
    foreach ($proj in $testProjects) {
        dotnet test $proj `
            --configuration Debug `
            --no-build `
            --results-directory TestResults `
            --logger "trx" `
            --collect:"XPlat Code Coverage" `
            -- DataCollectionRunSettings.DataCollectors.DataCollector.Configuration.Format=opencover
        if ($LASTEXITCODE -ne 0) {
            $failedTests += $proj
        }
    }

    Write-Host "Finalizing SonarQube analysis..."
    dotnet tool run dotnet-sonarscanner end /d:sonar.token="$token"
    if ($LASTEXITCODE -ne 0) {
        throw "SonarQube Scanner end failed."
    }

    if ($failedTests.Count -gt 0) {
        throw "Analysis uploaded, but these test projects failed: $($failedTests -join ', ')"
    }

    Write-Host "SonarQube scan completed!"
}
finally {
    # The scanner leaves its analysis config behind. If the file stays, ordinary
    # builds stop importing the analysis targets.
    if (Test-Path ".sonarqube/conf/SonarQubeAnalysisConfig.xml") {
        Remove-Item -Path ".sonarqube/conf/SonarQubeAnalysisConfig.xml" -Force -ErrorAction SilentlyContinue
    }

    Pop-Location
}
