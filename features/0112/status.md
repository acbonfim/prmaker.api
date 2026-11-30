# Status 0112

- Branch: `feature/0112` (prform.api-0112 e prform-app-0112), a partir de origin/master (depois da 0111 e dos fixes #253/#258/#259).
- Migração: `SkillOverrides0112` (GovernanceContext — tabela `governance.GovernanceSkillOverrides`). Chaves novas de configuração sem
  migração (ausente = padrão).
- Executor: sem versão nova — a chave `PRMAKE` roda como card comum no executor atual (workspace + repositórios do mapa, o que
  deixa o especialista ler o código do PRMake quando a pessoa tem o repositório).
- Merge: autorizado previamente pelo usuário (back e front juntos).

| Fase | Estado | Notas |
|---|---|---|
| B1 — ajustes no banco | ✅ | `GovernanceSkillOverride` (replace/append/add, várias skills no add, revisões com restaurar/desligar, recusa texto que libera regra fixa, arquivo só `.md` da skill), `SkillMarkdown` (títulos fora de bloco de código, seção com subseções, seção sumida vira orientação no fim), `IGovernanceSkillOverridesApplication` (conflito por revisão, evento da governança antes/depois) |
| B2 — skills vigentes | ✅ | `SkillsCatalog` guarda os arquivos; `ISkillOverlay`/`SkillOverlayProvider` (30 s + invalidação); `SkillsService` (versão = deploy sem ajuste; com ajuste hash do deploy + ajustes; pacote montado e guardado por versão; validação contra o deploy; prévia); `GET Skills` e `/{name}/package` na versão vigente; "Orientações da governança" no `Skills/rules?skill=`, `prmake_rules` e contexto dos especialistas; `Governance/skills…` |
| B3 — ações e ferramentas | ✅ | `SmartActionsCatalog` (20 ações, pontos setting/section/orientation/tool/kind/ref), `SmartActionsService` (estado, textos, gravar ponto pelo `PluginSettingsService` ou pelos ajustes, ferramenta/tipo um a um com validação e nova tentativa no conflito, `disabled` some do catálogo, histórico junto), `Governance/smart-actions`, `tools`, `tool-kinds`, `config-history`; chaves `TextRegenerateRules`, `HandoverInstructions`, `Specialist{Case,Desk,Prmake}Instructions`, `BaseAskInstructions` no catálogo 0086 |
| B4 — prompts configuráveis | ✅ | orientações a mais no claim do especialista (caso/gestão/PRMake) e do Pergunte pelo executor; Pergunte pelo provedor também |
| B5 — Especialista do PRMake | ✅ | `PrmakeKey`/`OwnerKey`, `CaseChat/PRMAKE` só admin (filtro), responde toda mensagem, prompt próprio (`especialista-do-prmake`), contexto da governança (`IPrmakeGovernanceContext`), regras da conversa, guardas "não é card" (DevOps, Home, evidências, prmake_card), MCP `prmake_gov_*` (leitura livre, gravação só admin, gravação como quem pediu), skill `especialista-do-prmake` + `references/prmake.md` |
| F1/F2/F3 — front | ✅ | aba Skills (lista com versão vigente/deploy/ajustes, leitor por seções com as principais regras, ajustar seção/orientação nova com prévia, histórico/voltar/desligar), aba Ações inteligentes (ações por grupo e pontos: prompt com variáveis e padrão, seção, orientação compartilhada, ferramenta/tipo; Ferramentas do especialista uma a uma; Histórico), painel do Especialista do PRMake (`cardType` `prmake`: sem ferramentas/itens de card, responde toda mensagem), Textos gerados e passagem lendo `TextRegenerateRules`/`HandoverInstructions` |
| Q1 — unidade | ✅ | specs do front 85 (skills-governance.logic + governança, lições, textos, conversa) · governance 96 (SkillOverrides0112Tests) · prform 822 (Skills0112Tests: versão/pacote/orientações, validação, prévia, catálogo × skills × 0086 × sementes, ferramentas, PRMAKE, instruções, ferramentas que agem) · executionplans 490 · solução compila |
| Q2 — e2e | ✅ | `.t0112/`: Postgres 18 isolado (55412, + schema auth para a conversa), auth falso, API (5112), migração `SkillOverrides0112` down/up 2x. `scenarios.py` 39/39 (A ajuste de skill: só admin, prévia, título exato, versão nova só da skill, pacote com o ajuste, regras com as orientações, 409, regra fixa recusada, seção inexistente; B `prmake-skills.sh update` instala a vigente, revisão nova chega, voltar/desligar volta ao deploy; C ações: só admin, prompt grava/409/`Skills/config` lê/padrão, orientação compartilhada muda as 4 skills da Situação e volta, seção append; D ferramentas: desligada some do catálogo, editar uma só, tipo inexistente recusado, tipo de sub-tarefa, histórico; E conversa PRMAKE só admin, não é card). Executor da 0112 em HOME temporário com claude FALSO: o pedido PRMAKE sai com o prompt `especialista-do-prmake`, as orientações a mais e o MCP do caso. MCP `prmake_gov_*` com api-key: leitura, prévia, gravar (Bia recusada, admin grava), desligar/religar ferramenta, prompt, histórico, desfazer. Chrome headless (`e2e/ui.mjs`, `shots/`) 14/14: aba Skills, ajustar seção pela tela (prévia → gravar → versão nova), Ações (grupos, resumo com prompt/seção/ferramentas), Ferramentas, Histórico, painel do especialista grava a mensagem, celular sem rolagem lateral. Achados corrigidos: ferramenta `rca-pdf` (não `rca`), JSON camelCase no MCP, título repetido no leitor, botão quebrando, subtítulo da conversa |

## Pendências (fora do código)

- Conversa real com o Especialista do PRMake (Claude de verdade): no harness o Claude Code não autentica com HOME
  isolado e rodar no HOME real instalaria as skills da API local — validar na primeira conversa em produção.
- A primeira instalação depois do deploy traz a skill nova `especialista-do-prmake` (SessionStart / executor).

## Log

- 2026-11-30 — backend e front implementados e testados (unidade + e2e local + telas). PRs abertos e mesclados (back e front juntos).
