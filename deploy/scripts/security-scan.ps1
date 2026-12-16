# Runs the OWASP ZAP baseline scan (passive scan + spider) in Docker against the running app.
# Needs Docker Desktop. The report is saved in TestResults\zap and opened at the end.
param([string]$Target = "http://host.docker.internal:5122")
$ErrorActionPreference = "Stop"
$root = Resolve-Path "$PSScriptRoot\..\.."
$out = Join-Path $root "TestResults\zap"
New-Item -ItemType Directory -Force $out | Out-Null
Copy-Item "$root\deploy\zap\rules.tsv" $out -Force
docker run --rm -v "${out}:/zap/wrk:rw" -t ghcr.io/zaproxy/zaproxy:stable `
    zap-baseline.py -t $Target -c rules.tsv -r zap-report.html -J zap-report.json -a -I
"Exit code $LASTEXITCODE (0 = no warnings, 2 = warnings, 1 = failures)"
Start-Process "$out\zap-report.html"
