<#
Sobe e derruba a stack de laboratorio em contêineres (docker-compose.lab.yml, ADR-034).
IMAGEM DE LABORATORIO, NAO E DE PRODUCAO: o Host roda em Development de proposito (ADR-032).
Gera senha, Bearer e segredo de webhook aleatorios em memoria, so para este processo; nada vai para arquivo.
Mexe APENAS no projeto compose "triway-lab-stack"; nunca toca em triway-local nem em outros contêineres.
Uso:
  .\scripts\lab-compose.ps1                 sobe (build, up, espera /health/ready)
  .\scripts\lab-compose.ps1 -Down           derruba contêineres e rede, mantem o volume do banco
  .\scripts\lab-compose.ps1 -Down -Volumes  derruba e remove tambem o volume do banco
  .\scripts\lab-compose.ps1 -Split          sobe a API (Role=api) e o worker (Role=worker) em contêineres separados
No modo -Split as chaves de auditoria e de segredos de webhook sao geradas uma vez e injetadas nos dois processos.
Compativel com Windows PowerShell 5.1 e PowerShell 7.
#>
param(
    [switch]$Down,
    [switch]$Volumes,
    [switch]$Split,
    [int]$TimeoutSeconds = 180
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$compose = Join-Path $root "docker-compose.lab.yml"
$project = "triway-lab-stack"
$hostPort = 5090

function Compose { docker compose -p $project --profile split --profile journal --profile journal-kafka -f $compose @args; if ($LASTEXITCODE -ne 0) { throw "docker compose falhou: $($args -join ' ')" } }

function New-Secret([int]$bytes) {
    $buffer = New-Object byte[] $bytes
    $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
    $rng.GetBytes($buffer); $rng.Dispose()
    return (($buffer | ForEach-Object { $_.ToString("x2") }) -join "")
}

# So para este processo. O volume ja inicializado mantem a senha antiga: use -Down -Volumes antes de subir de novo.
$env:LAB_PG_PASSWORD = New-Secret 24
$env:LAB_PSP_TOKEN = New-Secret 32
$env:LAB_WEBHOOK_SECRET = New-Secret 32
function New-Key { [Convert]::ToBase64String([byte[]]((New-Secret 32) -split '(..)' | Where-Object { $_ } | ForEach-Object { [Convert]::ToByte($_, 16) })) }
if ($Split) {
    $env:LAB_ROLE = "api"
    $env:LAB_AUDIT_KEY = New-Key
    $env:LAB_WEBHOOK_KEK = New-Key
    $env:LAB_WEBHOOK_KEK_ID = [guid]::NewGuid().ToString("N")
}
try {
    if ($Down) {
        $args2 = @("down", "--remove-orphans")
        if ($Volumes) { $args2 += "--volumes" }
        Compose @args2
        return
    }

    $volume = docker volume ls -q --filter "name=^${project}_pgdata$"
    if ($volume) { throw "O volume ${project}_pgdata ja existe com a senha de outra execucao. Rode antes: .\scripts\lab-compose.ps1 -Down -Volumes" }

    if ($Split) { Compose up --build -d } else { Compose up --build -d host localpsp }
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    $ready = $false
    while ((Get-Date) -lt $deadline) {
        try {
            $r = Invoke-WebRequest "http://127.0.0.1:$hostPort/health/ready" -UseBasicParsing -TimeoutSec 3
            if ($r.StatusCode -eq 200) { $ready = $true; break }
        } catch { }
        Start-Sleep -Seconds 2
    }
    Compose ps
    if (-not $ready) { throw "Host nao ficou pronto em $TimeoutSeconds s. Veja: docker compose -p $project -f docker-compose.lab.yml logs host" }
    "Host pronto em http://127.0.0.1:$hostPort (health/live e health/ready). PostgreSQL em 127.0.0.1:55433."
    "Para derrubar: .\scripts\lab-compose.ps1 -Down [-Volumes]. Laboratorio de cenarios (tools/Triway.Pay.Lab, ADR-033): ainda nao integrado."
}
finally {
    Remove-Item Env:LAB_PG_PASSWORD, Env:LAB_PSP_TOKEN, Env:LAB_WEBHOOK_SECRET, Env:LAB_ROLE, Env:LAB_AUDIT_KEY, Env:LAB_WEBHOOK_KEK, Env:LAB_WEBHOOK_KEK_ID -ErrorAction SilentlyContinue
}
