[CmdletBinding()]
param(
    [ValidateRange(4, 1000000)][int]$N = 10000,
    [switch]$IsBenchmark
)

$ErrorActionPreference = 'Stop'
$project = 'triway-r3-test'
$broker = "$project-rp1-1"
$run = [guid]::NewGuid().ToString('N')
$root = Split-Path -Parent $PSScriptRoot
$tests = 'tests/integration/Triway.Pay.Modules.Payments.Ingest.Kafka.Tests'
$directory = Join-Path $root ".r3-$run"
$projectFilter = "label=com.docker.compose.project=$project"
$runFilter = "label=triway.r3.run=$run"
$variables = 'TRIWAY_R3_RUN','TRIWAY_TEST_KAFKA_BOOTSTRAP','TRIWAY_R3_COUNT','TRIWAY_R3_SYNC','TRIWAY_R3_BENCHMARK'
$original = @{}
foreach ($key in $variables) { $original[$key] = [Environment]::GetEnvironmentVariable($key) }

function Invoke-LabDocker {
    & docker @args
    if ($LASTEXITCODE -ne 0) { throw "docker $args failed ($LASTEXITCODE)" }
}

function Assert-LabBroker {
    $ownedId = Invoke-LabDocker ps -a -q --no-trunc --filter $projectFilter --filter $runFilter --filter "name=^/$broker$"
    if (!$ownedId -or $ownedId -ne $brokerId) { throw "Unexpected owner for $broker" }
}

function Wait-LabRequest([string]$Request) {
    $deadline = [DateTime]::UtcNow.AddMinutes(5)
    while (!(Test-Path -LiteralPath (Join-Path $directory $Request))) {
        if ($process.HasExited -or [DateTime]::UtcNow -ge $deadline) { throw "Missing signal $Request" }
        Start-Sleep -Milliseconds 100
    }
}

$isProvisioning = $false
Push-Location $root
try {
    if ((Invoke-LabDocker ps -aq --filter $projectFilter) -or (Invoke-LabDocker network ls -q --filter $projectFilter)) {
        throw "Project $project already exists"
    }
    dotnet build $tests -c Release -p:RestoreLockedMode=true
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
    $env:TRIWAY_R3_RUN = $run
    $env:TRIWAY_TEST_KAFKA_BOOTSTRAP = '127.0.0.1:29092,127.0.0.1:29093,127.0.0.1:29094'
    $env:TRIWAY_R3_COUNT = "$N"
    $env:TRIWAY_R3_SYNC = $directory
    $env:TRIWAY_R3_BENCHMARK = $null
    New-Item -ItemType Directory -Path $directory | Out-Null
    $isProvisioning = $true
    Invoke-LabDocker compose -p $project -f docker-compose.lab-r3.yml --profile journal-kafka-r3 up -d --no-recreate --wait --wait-timeout 150 rp0 rp1 rp2
    $brokerId = Invoke-LabDocker ps -q --no-trunc --filter $projectFilter --filter $runFilter --filter "name=^/$broker$"
    Assert-LabBroker
    $log = Join-Path $directory 'test.log'
    $errors = Join-Path $directory 'error.log'
    $arguments = "test $tests -c Release --no-build --filter FullyQualifiedName~R3IntegrationTests.BrokerLossAsync --logger console;verbosity=detailed"
    $process = Start-Process -FilePath dotnet -ArgumentList $arguments -PassThru -WindowStyle Hidden -RedirectStandardOutput $log -RedirectStandardError $errors
    try {
        $null = $process.Handle
        Wait-LabRequest 'kill'
        Assert-LabBroker
        Invoke-LabDocker kill $broker
        if ((Invoke-LabDocker inspect -f '{{.State.Status}}' $broker) -ne 'exited') { throw 'Broker still running' }
        New-Item -ItemType File -Path (Join-Path $directory 'down') | Out-Null
        Wait-LabRequest 'restart'
        Assert-LabBroker
        Invoke-LabDocker start $broker
        $deadline = [DateTime]::UtcNow.AddSeconds(120)
        while ((Invoke-LabDocker inspect -f '{{.State.Health.Status}}' $broker) -ne 'healthy') {
            if ([DateTime]::UtcNow -ge $deadline) { throw 'Broker did not recover' }
            Start-Sleep -Seconds 2
        }
        New-Item -ItemType File -Path (Join-Path $directory 'healthy') | Out-Null
        if (!$process.WaitForExit(300000)) { throw 'Test timed out' }
        $process.WaitForExit()
        if ($process.ExitCode -ne 0) { throw 'Failover test failed' }
    }
    finally {
        if (!$process.HasExited) { $process.Kill() }
        Get-Content -LiteralPath $log, $errors
        $process.Dispose()
    }
    if ($IsBenchmark) {
        $env:TRIWAY_R3_BENCHMARK = '1'
        dotnet test $tests -c Release --no-build --filter FullyQualifiedName~R3IntegrationTests.CompareReplicationAsync --logger 'console;verbosity=detailed'
        if ($LASTEXITCODE -ne 0) { throw 'Benchmark failed' }
    }
}
finally {
    try {
        if ($isProvisioning) {
            $ids = @(Invoke-LabDocker ps -aq --filter $projectFilter --filter $runFilter)
            if ($ids) { Invoke-LabDocker rm -fv @ids }
            $networks = @(Invoke-LabDocker network ls -q --filter $projectFilter --filter $runFilter)
            if ($networks) { Invoke-LabDocker network rm @networks }
        }
    }
    finally {
        foreach ($key in $variables) { [Environment]::SetEnvironmentVariable($key, $original[$key]) }
        Pop-Location
        if (Test-Path -LiteralPath $directory) {
            Get-ChildItem -LiteralPath $directory -File | Remove-Item
            Remove-Item -LiteralPath $directory
        }
    }
}
