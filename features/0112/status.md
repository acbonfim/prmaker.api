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
| F1/F2/F3 — front | em andamento | abas Skills e Ações inteligentes, conversa do Especialista do PRMake, Textos gerados/passagem lendo as chaves novas |
| Q1 — unidade | ✅ (back) | governance 96 (SkillOverrides0112Tests) · prform 822 (Skills0112Tests: versão/pacote/orientações, validação, prévia, catálogo × skills × 0086 × sementes, ferramentas, PRMAKE, instruções, ferramentas que agem) · executionplans 490 · solução compila |
| Q2 — e2e | pendente | |

## Log

- 2026-11-30 — backend implementado e testado (unidade).
