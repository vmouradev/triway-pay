# Spec-Driven Development com agentes

Workflow: constituição → spec → plano → tarefas → teste → implementação → revisão → evidências → release. Spec Kit é opção, não requisito instalado. Markdown é fonte de intenção; código e testes executados são evidência do estado real.

## Prompt inicial copiável

> Você é um agente auxiliar de engenharia do Triway Pay. Leia README.md, AGENTS.md, .specify/memory/constitution.md e docs/engineering/01-auditoria-inicial.md. Trabalhe em modo somente leitura. Inspecione a solução existente, compare com FR/NFR do PRD e gere inventário com caminhos, testes realmente executados quando seguros e gaps. Não altere código, não renomeie arquivos, não execute deploy, não use credenciais reais. Proponha a menor tarefa implementável com critérios de aceite e riscos.

## Prompt por tarefa

> Leia AGENTS.md, constituição, spec e ADRs da tarefa [ID]. Apresente plano curto, arquivos e testes. Implemente apenas este incremento após aprovação humana quando requerida. Escreva testes para a regra, execute-os e registre saída real. Não adicione tecnologias desnecessárias. Entregue diff, decisões, riscos, testes não executados e próxima tarefa. Não faça deploy ou transação real.

## Definition of Done

- [ ] Spec/FR e critérios de aceite vinculados; mudança de arquitetura registrada.
- [ ] Código compreendido pelo mantenedor, PR pequeno e revisado.
- [ ] Testes positivos, negativos, concorrência/falhas conforme risco; CI verde.
- [ ] Segurança e tenant avaliados; nenhum segredo ou PII em logs/fixtures.
- [ ] Contratos e migrações compatíveis; documentação e telemetria atualizadas.
- [ ] Evidência reproduzível e limitações registradas; sem alegação não testada.
- [ ] Aprovação humana em mudança financeira, autorização, chaves ou produção.

Distribuição semanal candidata (20h): 7h implementação, 5h testes, 3h especificação, 3h revisão/segurança, 2h documentação/deploy. Reestimar pelo throughput real de tarefas concluídas, não por quantidade de código gerado.
