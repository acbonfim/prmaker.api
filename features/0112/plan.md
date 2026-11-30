# Plano 0112 — Skills e ações inteligentes na Governança + Especialista do PRMake

Branches `feature/0112` em `prform.api-0112` (back) e `prform-app-0112` (front), a partir da origin/master (depois da 0111 e
dos fixes #253/#258/#259).

## Decisões

- **Ajuste de skill = `GovernanceSkillOverride`** (schema `governance`, tabela `GovernanceSkillOverrides`): `Skills` (jsonb,
  lista), `File` (padrão `SKILL.md`, só `.md`), `Heading` (texto do título), `Mode`:
  - `replace` — substitui o corpo da seção (do título até o próximo título de nível ≤; subseções inclusas);
  - `append` — acrescenta no fim da seção;
  - `add` — orientação nova: seção `## <Heading>` no fim do arquivo; pode valer para **várias skills** (orientação
    compartilhada, ex.: "Situação atual" nas skills que escrevem a situação).
  `Status` active/disabled, `Revision`, `History` (jsonb: revisão, texto, modo, status, motivo, quem, quando, origem
  screen|specialist), `Reason`, `Origin`. Único por (skill do replace/append, arquivo, título) — `add` por título.
  Títulos lidos fora de blocos de código. Seção que sumiu num deploy → vira `add` no fim com aviso ("seção não existe mais").
- **Composição no servidor** (`SkillsService`, host): base do deploy (`SkillsCatalog`, em memória, agora guarda os bytes)
  + ajustes ativos (`SkillOverlayProvider`, fotografia do banco com 30 s e invalidação ao gravar). Sem ajuste a versão é
  a do deploy (ninguém reinstala por causa desta feature); com ajuste, `sha256(versão do deploy + id/revisão/texto de cada
  ajuste)[..12]`. Pacote com ajuste montado sob demanda e guardado por versão. `GET Skills`, `/{name}/package` passam a
  usar a versão vigente → o SessionStart e o `update --quiet` do executor instalam a nova.
- **Sessões já abertas**: `Skills/rules?skill=` e `prmake_rules` acrescentam "## Orientações da governança (skill X,
  versão V)" com os ajustes ativos (teto de 12 mil caracteres; acima, só os títulos + "atualize a skill"). O contexto do
  especialista do caso/gestão/PRMake também.
- **Ações inteligentes = catálogo no código** (`SmartActionsCatalog`): ação (chave, grupo, nome, descrição, onde roda) +
  pontos de configuração:
  - `setting` — chave do `PluginSettingsCatalog` (prompt/texto; grava pelo `PluginSettingsService`, com histórico e
    concorrência);
  - `section` — seção de uma skill (ajuste replace/append);
  - `orientation` — orientação compartilhada (`add`) por título e lista de skills;
  - `tool` / `kind` — ferramenta do especialista / tipo de sub-tarefa;
  - `ref` — seção relacionada só para leitura (onde a skill trata disso hoje).
  Teste confere que toda seção citada existe nas skills do repositório e toda chave existe no catálogo 0086.
- **Prompts fixos que viram configuração** (com o texto de hoje como padrão, vazio = padrão):
  - "Skills Configurations" (chaves novas):
    - `SpecialistCaseInstructions`, `SpecialistDeskInstructions`, `SpecialistPrmakeInstructions` — acrescentadas no
      claim ao prompt do especialista;
    - `BaseAskInstructions` — no Pergunte pelo executor e pelo provedor.
  - "AI Configurations": `TextRegenerateRules` (Textos gerados → gerar de novo) e `HandoverInstructions` (pedido da passagem de
    conhecimento), lidos pelo front.
- **Ferramentas**: continuam em `WorkItemTemplates`/`WorkItemTaskKinds` ("Skills Configurations"); a governança edita
  **uma** ferramenta/tipo (troca o elemento do array e grava pelo `PluginSettingsService` com `expected`), valida a forma
  (chave, tarefas, tipos existentes) e aceita `disabled: true` — a ferramenta desligada some do catálogo do especialista
  e da tela.
- **Especialista do PRMake = conversa `PRMAKE`** (mesmas tabelas/endpoints/fila/token do especialista do caso;
  `PrmakeKey`):
  - conversa única dos administradores;
  - `CaseChat/PRMAKE` só admin (filtro);
  - responde toda mensagem, mesmo com várias pessoas;
  - não é card do DevOps (os pontos que conferem "não é card" usam `OwnerKey.IsCard`);
  - prompt próprio com a skill nova `especialista-do-prmake`;
  - contexto: skills e versões, ajustes recentes, modo da governança, conversa.
  - Roda no executor de quem pediu (o executor antigo já serve: chave desconhecida = pasta do workspace + repositórios do
    mapa, o que deixa ele ler o código do PRMake quando a pessoa tem o repositório).
- **MCP da governança** (`GovernanceConfigMcpTools`):
  - `prmake_gov_skills`, `prmake_gov_skill`, `prmake_gov_skill_save`, `prmake_gov_skill_revert`;
  - `prmake_gov_actions`, `prmake_gov_setting_save`;
  - `prmake_gov_tools`, `prmake_gov_tool_save`, `prmake_gov_kind_save`;
  - `prmake_gov_history`.
  Leitura: qualquer pessoa autenticada. Gravação: só **admin** (quem pediu, no token do especialista) — as de gravação
  entram nas `ActingTools` (cartão de ação na conversa) e o especialista confirma antes por escolha clicável (skill).
- **Auditoria**: cada gravação vira evento `governance` (antes/depois) na trilha + histórico próprio (ajuste) ou do
  `PluginSettingHistory` (prompt/ferramenta). `GET Governance/config-history` junta os dois.

## Fases

| Fase | O que | Depende |
|---|---|---|
| B1 | Governança: `GovernanceSkillOverride` + migração `SkillOverrides0112`, aplicação (`IGovernanceSkillOverridesApplication`: listar, gravar, voltar revisão, desligar), `SkillMarkdown` (títulos fora de código, seções, aplicar ajustes) no domínio | — |
| B2 | Host: `SkillsCatalog` com arquivos, `SkillOverlayProvider`, `SkillsService` (versão vigente, pacote, arquivo vigente, seções); `SkillsController` usa a vigente; orientações em `Skills/rules`/`prmake_rules`/contexto; `GovernanceSkillsController` (`Governance/skills…`) | B1 |
| B3 | `SmartActionsCatalog` + `GovernanceSmartActionsController` (`Governance/smart-actions`, gravar ponto), ferramentas (`Governance/tools`, `tool-kinds`, `disabled` no `WorkItemToolsService`), chaves novas + catálogo 0086 (sem migração: chave ausente = padrão), `config-history` | B2 |
| B4 | Prompts configuráveis: instruções extras no claim do especialista e no Pergunte | B3 |
| B5 | Especialista do PRMake: `PrmakeKey`/`OwnerKey`, filtro admin, prompt, contexto, regras, `AsksSpecialist`, MCP `prmake_gov_*`, skill `especialista-do-prmake` (+ referência do PRMake) | B2, B3 |
| F1 | Front: aba Skills (lista, leitor por seções, ajuste com prévia, histórico/voltar) + painel do Especialista do PRMake | B2, B5 |
| F2 | Front: aba Ações inteligentes (pontos, editores, ferramentas uma a uma), Textos gerados/passagem lendo as chaves novas | B3 |
| Q1 | Unidade: governance (SkillMarkdown, ajustes), prform (SkillsService versão/pacote/regras, catálogo de ações × skills, ferramentas, PRMAKE), specs do front | todas |
| Q2 | e2e `.t0112/`: Postgres isolado, migração 2x, API; ajuste → versão nova → `prmake-skills.sh update` instala; telas no Chrome headless | Q1 |
