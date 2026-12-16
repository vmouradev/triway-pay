#!/usr/bin/env python3
"""Portão de auto-mesclagem de PRs do Triway Pay (política em docs/engineering/07-revisao-de-prs.md).

Padrão: só avalia (dry-run). Mescla apenas com --merge E se o PR passar em TODAS as regras.
Regra de ouro (AGENTS.md): dinheiro, autorização, chaves, migrações, contratos, CI e dependências
SEMPRE precisam de revisão humana; aqui a lista de caminhos seguros é uma allowlist, não uma denylist.

Uso: python scripts/pr-gate.py <numero> [--reviewed] [--merge]
     python scripts/pr-gate.py --self-test
"""
import fnmatch
import json
import subprocess
import sys

# Allowlist: um PR só é elegível se TODOS os arquivos casarem aqui e NENHUM casar com NEVER.
SAFE = [
    "README.md",
    "docs/product/*",
    "docs/engineering/*.md",
    "docs/operations/*",
    "docs/ux/*",
]
# Mesmo dentro de SAFE, nunca é auto-mesclável (decisões e contratos exigem humano).
NEVER = [
    "docs/engineering/*decis*",
    "docs/engineering/06-*",
    "AGENTS.md",
    "SECURITY.md",
    ".specify/*",
    ".github/*",
]
MAX_FILES = 25


def classify(files):
    """Devolve (elegivel, motivos). `files` = lista de caminhos alterados (com / ou \\)."""
    reasons = []
    if not files:
        return False, ["PR sem arquivos"]
    if len(files) > MAX_FILES:
        reasons.append(f"mais de {MAX_FILES} arquivos")
    for raw in files:
        f = raw.replace("\\", "/")
        if ".." in f.split("/") or f.startswith("/"):
            reasons.append(f"{f}: caminho suspeito")
        elif any(fnmatch.fnmatch(f, p) for p in NEVER):
            reasons.append(f"{f}: exige revisão humana (lista NEVER)")
        elif not any(fnmatch.fnmatch(f, p) for p in SAFE):
            reasons.append(f"{f}: fora da allowlist de baixo risco")
    return not reasons, reasons


def gh(*args):
    return subprocess.run(["gh", *args], capture_output=True, text=True, check=True).stdout


def evaluate(number, reviewed):
    pr = json.loads(gh("pr", "view", str(number), "--json",
                       "state,isDraft,mergeable,mergeStateStatus,files,labels,headRefName,baseRefName"))
    files = [f["path"] for f in pr["files"]]
    ok, reasons = classify(files)
    if pr["state"] != "OPEN":
        ok, reasons = False, reasons + [f"estado {pr['state']}"]
    if pr["isDraft"]:
        ok, reasons = False, reasons + ["PR é rascunho"]
    if pr["mergeable"] != "MERGEABLE" or pr["mergeStateStatus"] != "CLEAN":
        ok, reasons = False, reasons + [f"não está limpo ({pr['mergeable']}/{pr['mergeStateStatus']})"]
    if any(label["name"] == "precisa-humano" for label in pr["labels"]):
        ok, reasons = False, reasons + ["rótulo precisa-humano"]
    if not reviewed:
        ok, reasons = False, reasons + ["sem --reviewed (parecer do revisor não confirmado)"]
    return ok, reasons, files


def self_test():
    cases = [
        (["docs/product/01-visao.md"], True),
        (["README.md", "docs/engineering/03-backlog.md"], True),
        (["src/Triway.Pay.Api/PaymentEndpoints.cs"], False),
        (["docs/architecture/adr/006-ports-and-adapters.md"], False),
        (["docs/security/01-threat-model.md"], False),
        (["docs/engineering/06-sprint0-decisoes.md"], False),
        (["docs/product/a.md", "tests/x.cs"], False),
        (["src\\Triway.Pay.SharedKernel\\Money.cs"], False),
        (["AGENTS.md"], False),
        ([".github/workflows/ci.yml"], False),
        (["docs/../src/x.cs"], False),
        (["docs/product/../../src/x.cs"], False),
        (["packages.lock.json"], False),
        ([], False),
        ([f"docs/product/{i}.md" for i in range(MAX_FILES + 1)], False),
    ]
    bad = [(files, want) for files, want in cases if classify(files)[0] != want]
    for files, want in bad:
        print("FALHOU:", files, "esperado", want)
    print("self-test:", "OK" if not bad else "FALHA", f"({len(cases)} casos)")
    return 0 if not bad else 1


def main(argv):
    if "--self-test" in argv:
        return self_test()
    numbers = [a for a in argv if a.isdigit()]
    if len(numbers) != 1:
        print(__doc__)
        return 2
    ok, reasons, files = evaluate(numbers[0], "--reviewed" in argv)
    print(json.dumps({"pr": int(numbers[0]), "autoMerge": ok, "files": len(files), "reasons": reasons},
                     ensure_ascii=False, indent=2))
    if ok and "--merge" in argv:
        gh("pr", "merge", numbers[0], "--merge")
        print(f"PR #{numbers[0]} mesclado.")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
