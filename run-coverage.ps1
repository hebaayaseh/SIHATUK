# Run from the solution folder (where Sehatak.Tests lives). Needs Docker running (Testcontainers).
# One time:  dotnet tool install -g dotnet-reportgenerator-globaltool
$ErrorActionPreference = "Stop"
Remove-Item -Recurse -Force .\coverage-results, .\coverage-report -ErrorAction SilentlyContinue

dotnet test .\Sehatak.Tests\Sehatak.Tests.csproj `
  --filter "Category!=KnownBug" `
  --collect:"XPlat Code Coverage" `
  --settings .\coverage.runsettings `
  --results-directory .\coverage-results

reportgenerator `
  -reports:".\coverage-results\**\coverage.cobertura.xml" `
  -targetdir:".\coverage-report" `
  -reporttypes:"Html;TextSummary;MarkdownSummaryGithub" `
  -assemblyfilters:"+Sehatak.*"

Get-Content .\coverage-report\Summary.txt
Write-Host "Open coverage-report\index.html  (sort by 'Line coverage' ascending to see the gaps)"
