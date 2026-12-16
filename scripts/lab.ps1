<#
Laboratorio de simulacao local (ADR-033): sobe o ambiente, roda os cenarios e encerra o que iniciou.
Somente desenvolvimento, dados sinteticos, tudo em 127.0.0.1. Nunca aponte para ambiente real.

  - Reutiliza o container PostgreSQL descartavel (padrao triway-local) e cria SO o banco dedicado triway_lab
    e dois papeis (lab_app dono do banco, lab_reader so leitura) com senhas aleatorias desta execucao.
    Nenhum outro banco e tocado. As senhas e tokens vivem apenas em variaveis do processo e nunca vao a disco.
  - Inicia o simulador de PSP e o Host em Development em portas livres, guarda os PIDs e para SOMENTE esses.
  - Compativel com Windows PowerShell 5.1 e PowerShell 7.

Uso: pwsh scripts/lab.ps1 [-Only S1,S4] [-Reset] [-Container triway-local]
  -Reset  descarta e recria o banco triway_lab (apenas ele) antes de rodar.
Codigo de saida: 0 todos PASS, 1 falha de cenario/invariante, 2 ambiente indisponivel.
#>
param(
    [string[]]$Only = @(),
    [string]$Container = "triway-local",
    [switch]$Reset
)
$ErrorActionPreference = "Stop"
$Only = @($Only | ForEach-Object { $_ -split "," } | Where-Object { $_ })
$root = Split-Path -Parent $PSScriptRoot
$db = "triway_lab"
$started = @()
$logs = Join-Path ([IO.Path]::GetTempPath()) ("triway-lab-" + [Guid]::NewGuid().ToString("N").Substring(0, 8))
New-Item -ItemType Directory -Path $logs | Out-Null

function New-Secret { -join ((1..32) | ForEach-Object { "{0:x}" -f (Get-Random -Maximum 16) }) }
function Get-FreePort([int]$from) {
    for ($p = $from; $p -lt $from + 100; $p++) {
        $l = New-Object Net.Sockets.TcpListener([Net.IPAddress]::Loopback, $p)
        try { $l.Start(); $l.Stop(); return $p } catch { }
    }
    throw "sem porta livre a partir de $from"
}
function Invoke-Psql([string]$database, [string]$sql) {
    $out = $sql | docker exec -i $Container psql -U postgres -d $database -v ON_ERROR_STOP=1 -At
    if ($LASTEXITCODE -ne 0) { throw "psql falhou em $database" }
    return $out
}
function Start-Lab([string]$dll, [string[]]$arguments, [string]$name) {
    $p = Start-Process dotnet -ArgumentList (@($dll) + $arguments) -WindowStyle Hidden -PassThru `
        -RedirectStandardOutput (Join-Path $logs "$name.out.log") -RedirectStandardError (Join-Path $logs "$name.err.log")
    $script:started += $p
    return $p
}

try {
    if ((docker inspect -f "{{.State.Running}}" $Container 2>$null) -ne "true") {
        Write-Host "Container $Container nao esta rodando. Veja docs/operations/01-executar-localmente.md."
        exit 2
    }
    $appPassword = New-Secret
    $readerPassword = New-Secret
    $exists = Invoke-Psql "postgres" "SELECT 1 FROM pg_database WHERE datname = '$db'"
    if ($Reset -and $exists) {
        Invoke-Psql "postgres" "DROP DATABASE $db WITH (FORCE)" | Out-Null
        $exists = $null
    }
    Invoke-Psql "postgres" @"
SELECT 'CREATE ROLE lab_app LOGIN' WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'lab_app') \gexec
SELECT 'CREATE ROLE lab_reader LOGIN' WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'lab_reader') \gexec
ALTER ROLE lab_app PASSWORD '$appPassword';
ALTER ROLE lab_reader PASSWORD '$readerPassword';
"@ | Out-Null
    if (-not $exists) { Invoke-Psql "postgres" "CREATE DATABASE $db OWNER lab_app" | Out-Null }

    Write-Host "Compilando..."
    dotnet build (Join-Path $root "Triway.Pay.sln") --nologo -v q | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "build falhou" }
    $hostDll = Join-Path $root "src/Triway.Pay.Host/bin/Debug/net10.0/Triway.Pay.Host.dll"
    $pspDll = Join-Path $root "tools/Triway.Pay.LocalPsp/bin/Debug/net10.0/Triway.Pay.LocalPsp.dll"
    $labDll = Join-Path $root "tools/Triway.Pay.Lab/bin/Debug/net10.0/triway-lab.dll"

    $pgPort = ((docker port $Container 5432/tcp) -split ":")[-1]
    $env:ConnectionStrings__Payments = "Host=127.0.0.1;Port=$pgPort;Database=$db;Username=lab_app;Password=$appPassword"
    $env:DOTNET_ENVIRONMENT = "Development"
    dotnet $hostDll migrate | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "migrations falharam" }
    Invoke-Psql $db @"
GRANT CONNECT ON DATABASE $db TO lab_reader;
GRANT USAGE ON SCHEMA public TO lab_reader;
GRANT SELECT ON ALL TABLES IN SCHEMA public TO lab_reader;
ALTER DEFAULT PRIVILEGES FOR ROLE lab_app IN SCHEMA public GRANT SELECT ON TABLES TO lab_reader;
"@ | Out-Null

    $pspPort = Get-FreePort 5091
    $hostPort = Get-FreePort 5090
    $pspUrl = "http://127.0.0.1:$pspPort"
    $env:Psp__LocalPsp__BaseUrl = $pspUrl
    $env:Psp__LocalPsp__Token = New-Secret
    $env:Webhook__Secret = (New-Secret) + (New-Secret)
    Remove-Item Env:ConnectionStrings__Payments
    Start-Lab $pspDll @("--urls", $pspUrl) "psp" | Out-Null

    $env:ConnectionStrings__Payments = "Host=127.0.0.1;Port=$pgPort;Database=$db;Username=lab_app;Password=$appPassword"
    $env:Psp__Mode = "Fake"
    $env:Psp__Provider = "LocalPsp"
    $env:App__LocalDev = "true"
    Start-Lab $hostDll @("--urls", "http://127.0.0.1:$hostPort") "host" | Out-Null
    Remove-Item Env:Psp__LocalPsp__Token, Env:Webhook__Secret, Env:Psp__Provider, Env:App__LocalDev

    $ready = $false
    for ($i = 0; $i -lt 60 -and -not $ready; $i++) {
        Start-Sleep -Seconds 1
        try { $ready = (Invoke-WebRequest "http://127.0.0.1:$hostPort/health/ready" -UseBasicParsing).StatusCode -eq 200 } catch { }
    }
    if (-not $ready) { Write-Host "Host nao ficou pronto. Logs em $logs"; exit 2 }

    $env:LAB_BASE_URL = "http://127.0.0.1:$hostPort"
    $env:LAB_DB_WRITE = "Host=127.0.0.1;Port=$pgPort;Database=$db;Username=lab_app;Password=$appPassword"
    $env:LAB_DB_READ = "Host=127.0.0.1;Port=$pgPort;Database=$db;Username=lab_reader;Password=$readerPassword"
    $env:LAB_LOCAL_PSP = "1"
    dotnet $labDll run @Only
    $code = $LASTEXITCODE
}
finally {
    foreach ($p in $started) { if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force } }
    Remove-Item Env:LAB_BASE_URL, Env:LAB_DB_WRITE, Env:LAB_DB_READ, Env:LAB_LOCAL_PSP, Env:ConnectionStrings__Payments,
        Env:Psp__Mode, Env:Psp__LocalPsp__BaseUrl, Env:DOTNET_ENVIRONMENT -ErrorAction SilentlyContinue
    Write-Host "Logs do Host e do simulador em $logs"
}
exit $code
