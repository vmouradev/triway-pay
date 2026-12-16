<#
Ensaio de backup e restore do PostgreSQL descartavel de desenvolvimento (spec 002).
Faz pg_dump do banco de origem, restaura em um banco temporario, compara contagens e checksum do razao,
verifica que nao ha lancamentos desbalanceados e remove o banco temporario.
Use somente com o container de desenvolvimento. Nao aponta para producao e nao imprime segredos.
Compativel com Windows PowerShell 5.1 e PowerShell 7.
#>
param(
    [string]$Container = "triway-local",
    [string]$Source = "triway"
)
$ErrorActionPreference = "Stop"
$drill = "triway_drill_" + (Get-Date -Format "yyyyMMddHHmmss")
$dump = "/tmp/$drill.dump"
$tables = @("tenants", "payments", "payment_transitions", "refunds", "journals", "ledger_entries", "outbox",
    "audit_log_events", "api_clients", "statement_lines", "review_cases")

function Psql([string]$db, [string]$sql) {
    $out = docker exec $Container psql -U postgres -d $db -At -c $sql
    if ($LASTEXITCODE -ne 0) { throw "psql falhou em $db" }
    return ($out -join "`n").Trim()
}

$started = Get-Date
docker exec $Container sh -c "pg_dump -U postgres -Fc $Source > $dump"
if ($LASTEXITCODE -ne 0) { throw "pg_dump falhou" }
docker exec $Container createdb -U postgres $drill
if ($LASTEXITCODE -ne 0) { throw "createdb falhou" }
$failures = 0
try {
    docker exec $Container pg_restore -U postgres -d $drill --no-owner $dump
    if ($LASTEXITCODE -ne 0) { throw "pg_restore falhou" }
    $elapsed = [int]((Get-Date) - $started).TotalSeconds

    foreach ($t in $tables) {
        $a = Psql $Source "select count(*) from $t"
        $b = Psql $drill "select count(*) from $t"
        $ok = $a -eq $b
        if (-not $ok) { $failures++ }
        "{0,-22} origem={1,-6} restaurado={2,-6} {3}" -f $t, $a, $b, $(if ($ok) { "OK" } else { "DIVERGE" })
    }

    $sum = "select coalesce(md5(string_agg(tenant_id::text||journal_id::text||account_id::text||currency||side||amount_minor::text, ',' order by journal_id, account_id, side, amount_minor)),'vazio') from ledger_entries"
    $ca = Psql $Source $sum
    $cb = Psql $drill $sum
    $ok = $ca -eq $cb
    if (-not $ok) { $failures++ }
    "{0,-22} {1}" -f "checksum do razao", $(if ($ok) { "OK" } else { "DIVERGE" })

    $unbalanced = Psql $drill "select count(*) from (select journal_id, currency from ledger_entries group by 1,2 having sum(case side when 'Debit' then amount_minor else -amount_minor end) <> 0) x"
    if ($unbalanced -ne "0") { $failures++ }
    "{0,-22} {1} {2}" -f "lancamentos desbalanceados", $unbalanced, $(if ($unbalanced -eq "0") { "OK" } else { "FALHA" })
    "restauracao concluida em $elapsed s (banco de desenvolvimento, nao representa RPO/RTO reais)"
}
finally {
    docker exec $Container dropdb -U postgres --if-exists $drill | Out-Null
    docker exec $Container rm -f $dump | Out-Null
}
if ($failures -gt 0) { "FALHAS: $failures"; exit 1 }
"ENSAIO OK"
