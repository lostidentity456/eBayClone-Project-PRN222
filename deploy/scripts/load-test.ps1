# Runs the JMeter load test on this computer and opens the HTML report.
# Start the app first with high limits (one IP sends all requests):
#   $env:RateLimit__PerMinute="1000000"; $env:RateLimit__ApiPerMinute="1000000"
#   dotnet run --project src/CloneEbay.Web --launch-profile http
param([string]$TargetHost = "localhost", [int]$Port = 5122, [int]$Users = 50, [int]$Seconds = 60)
$ErrorActionPreference = "Stop"
$root = Resolve-Path "$PSScriptRoot\..\.."
$jmeter = (Get-Command jmeter.bat -ErrorAction SilentlyContinue).Source
if (-not $jmeter) { $jmeter = "$env:LOCALAPPDATA\Programs\JMeter\bin\jmeter.bat" }
$out = Join-Path $root "TestResults\jmeter-$(Get-Date -Format yyyyMMdd-HHmmss)"
New-Item -ItemType Directory -Force $out | Out-Null
& $jmeter -n -t "$root\deploy\jmeter\loadtest.jmx" "-JHOST=$TargetHost" "-JPORT=$Port" "-JTHREADS=$Users" "-JDURATION=$Seconds" -l "$out\results.jtl" -e -o "$out\report"
$rows = Import-Csv "$out\results.jtl"
$bad = @($rows | Where-Object success -ne "true")
"{0} requests, {1} failed, slowest {2} ms" -f $rows.Count, $bad.Count, (($rows | Measure-Object { [int]$_.elapsed } -Maximum).Maximum)
Start-Process "$out\report\index.html"
if ($bad.Count -gt 0) { exit 1 }
