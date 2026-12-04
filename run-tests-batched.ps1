<#
  يشغّل الاختبارات على دفعات (كل دفعة = كم كلاس من نفس الـ namespace) وينظف Docker بين الدفعات.
  التشغيل من مجلد الحل (اللي فيه Sehatak.Tests):
      .\run-tests-batched.ps1
      .\run-tests-batched.ps1 -ClassesPerBatch 8          # دفعات أصغر إذا لسا في ذاكرة
      .\run-tests-batched.ps1 -OnlyNamespace Appointments  # namespace واحد
      .\run-tests-batched.ps1 -IncludeSlow                 # بما فيها Category=Slow
#>
param(
    [string]$Project = "Sehatak.Tests\Sehatak.Tests.csproj",
    [string]$SourceRoot = "Sehatak.Tests",
    [int]$ClassesPerBatch = 12,
    [string]$OnlyNamespace = "",
    [switch]$IncludeSlow
)

$ErrorActionPreference = "Continue"
$out = Join-Path (Get-Location) "TestResults-batched"
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory -Path $out | Out-Null

function Clear-Docker {
    $ids = docker ps -aq
    foreach ($id in $ids) { if ($id) { docker rm -f $id | Out-Null } }
}

# ---- 1) اكتشاف الكلاسات حسب الـ namespace ----
$groups = @{}
$files = Get-ChildItem -Path $SourceRoot -Recurse -Filter *.cs |
    Where-Object { $_.FullName -notmatch '\\(obj|bin)\\' }
foreach ($f in $files) {
    $text = Get-Content $f.FullName -Raw
    if ($text -notmatch '\[(Fact|Theory)') { continue }
    $ns = [regex]::Match($text, '(?m)^\s*namespace\s+([\w\.]+)').Groups[1].Value
    if (-not $ns) { continue }
    $classes = [regex]::Matches($text, '(?m)^\s*public\s+(?:sealed\s+|partial\s+)*class\s+(\w+)') | ForEach-Object { $_.Groups[1].Value }
    foreach ($c in $classes) {
        if (-not $groups.ContainsKey($ns)) { $groups[$ns] = New-Object System.Collections.Generic.List[string] }
        if (-not $groups[$ns].Contains($c)) { $groups[$ns].Add($c) }
    }
}
if ($OnlyNamespace) { $keys = $groups.Keys | Where-Object { $_ -like "*$OnlyNamespace*" } | Sort-Object }
else { $keys = $groups.Keys | Sort-Object }

# ---- 2) بناء الدفعات ----
$batches = @()
foreach ($ns in $keys) {
    $list = @($groups[$ns] | Sort-Object)
    for ($i = 0; $i -lt $list.Count; $i += $ClassesPerBatch) {
        $chunk = @($list[$i..([Math]::Min($i + $ClassesPerBatch, $list.Count) - 1)])
        $filter = "(" + (($chunk | ForEach-Object { "FullyQualifiedName~$ns.$_." }) -join "|") + ")"
        if (-not $IncludeSlow) { $filter += "&Category!=Slow" }
        $batches += [pscustomobject]@{ Namespace = $ns; Classes = $chunk.Count; Filter = $filter }
    }
}
Write-Host "عدد الدفعات: $($batches.Count)" -ForegroundColor Cyan

# ---- 3) بناء مرة وحدة ----
Write-Host "dotnet build ..." -ForegroundColor Cyan
dotnet build $Project -c Debug --nologo -v q
if ($LASTEXITCODE -ne 0) { Write-Host "البناء فشل، وقفت." -ForegroundColor Red; exit 1 }

# ---- 4) التشغيل ----
$watch = [Diagnostics.Stopwatch]::StartNew()
$n = 0
foreach ($b in $batches) {
    $n++
    Clear-Docker
    $name = "{0:D3}-{1}" -f $n, ($b.Namespace -replace '[^\w]', '_')
    Write-Host ("[{0}/{1}] {2} ({3} classes)" -f $n, $batches.Count, $b.Namespace, $b.Classes) -ForegroundColor Yellow
    dotnet test $Project --no-build --nologo --filter $b.Filter `
        --results-directory $out --logger "trx;LogFileName=$name.trx" | Out-Null
    Write-Host ("   elapsed {0:N1} min" -f $watch.Elapsed.TotalMinutes)
}
Clear-Docker

# ---- 5) تجميع النتائج ----
$ns = @{ t = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010" }
$total = 0; $passed = 0; $failed = 0; $notRun = 0
$all = New-Object System.Collections.Generic.List[object]
$bad = New-Object System.Collections.Generic.List[object]
foreach ($trx in Get-ChildItem $out -Filter *.trx) {
    [xml]$x = Get-Content $trx.FullName
    $c = $x.TestRun.ResultSummary.Counters
    $total += [int]$c.total; $passed += [int]$c.passed; $failed += [int]$c.failed; $notRun += [int]$c.notExecuted
    $results = Select-Xml -Xml $x -XPath "//t:UnitTestResult" -Namespace $ns | ForEach-Object { $_.Node }
    foreach ($r in $results) {
        $sec = [TimeSpan]::Parse($r.duration).TotalSeconds
        $all.Add([pscustomobject]@{ Name = $r.testName; Sec = [math]::Round($sec, 1) })
        if ($r.outcome -eq "Failed") {
            $msg = $r.Output.ErrorInfo.Message
            if ($msg -and $msg.Length -gt 300) { $msg = $msg.Substring(0, 300) }
            $bad.Add([pscustomobject]@{ Name = $r.testName; Message = $msg })
        }
    }
}

$summary = Join-Path $out "summary.txt"
$lines = @()
$lines += "Total=$total Passed=$passed Failed=$failed NotExecuted=$notRun"
$lines += ("Duration: {0:N1} min" -f $watch.Elapsed.TotalMinutes)
$lines += ""
$lines += "== Slowest 20 =="
$lines += ($all | Sort-Object Sec -Descending | Select-Object -First 20 | ForEach-Object { "{0,8}s  {1}" -f $_.Sec, $_.Name })
$lines += ""
$lines += "== Failed ($($bad.Count)) =="
$lines += ($bad | ForEach-Object { "- $($_.Name)`n    $($_.Message)" })
$lines | Set-Content $summary -Encoding UTF8
$lines | ForEach-Object { Write-Host $_ }
Write-Host "`nالملخص انحفظ في: $summary" -ForegroundColor Green
