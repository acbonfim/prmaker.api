# 0115 — plano

Branches `feature/0115` (backend `prform.api-0115`, front `prform-app-0115`). Spec: `spec.md`.

## Decisões
- **Fotografia da conversa** (`ExecutionCodeRef.FromConversation`): gravada pelo token do caso (especialista) fica
  sempre no nível do card (`PlanId` nulo — as cabeças do card juntam plano e card, a mais nova por ref vence) e marcada
  como da conversa. Quando um item de trabalho / plano / análise que passa pelo `CodeCitationGate` cita a ref, ela deixa
  de ser da conversa (promovida) — limpar a conversa não quebra item.
- **Captura pelo GitHub (servidor)**: `prmake_github_search` (busca de código), `prmake_github_file` (linhas de um
  arquivo numa branch) e `prmake_github_code_ref` (fotografia capturada do GitHub, foco ± `CodeRefContextLines`). Rodam com a
  integração GitHub de quem pediu (`ActingTools`). Perfil `dev` pode continuar pelo clone (`prmake-plan.sh coderef`) — o
  guarda do caso passa a aceitar `PUT/PATCH ExecutionPlan/card/{card}/code-refs/{ref}` do próprio caso (antes negava).
- **Resposta com código sem fotografia é recusada** (`CaseChatApplication.ReplyAsync`): toda citação `caminho:linhas` e
  `ref:` do texto precisa de fotografia no caso; a recusa diz como gravar (clone ou GitHub) ou citar o item da Base.
- **`/clear` apaga de verdade** os arquivos da conversa (`CaseFiles` + conteúdo) e as fotografias da conversa
  (não promovidas). Mensagens continuam com `DeletedAt` (registro), propostas/ações como hoje.
- **Excluir épico** (`DELETE Epics/{n}`, `admin`/`management`): recusa com item de trabalho rodando; cancela o pedido do
  especialista; apaga épico (cards e histórias em cascata), conversa `E<n>` inteira (chat, leitores, mensagens, arquivos,
  pontos, propostas, ações), itens de trabalho `E<n>` (sub-tarefas, logs, execuções, arquivos, entregas em cascata),
  relatados que apontam para itens do épico e as fotografias `E<n>`. Pedidos da fila ficam (histórico de uso/custo).
- **Perfil `management`**: sem clone, sem banco do cliente, sem AWS CLI — mas lê código pelo GitHub do PRMake.
- **Engenharia reversa primeiro** nas três skills de especialista.

## Fases
| Fase | O quê | Depende |
|---|---|---|
| B1 | Domínio + migração `CodeRefConversation0115` (`FromConversation`), repositórios (apagar fotografias da conversa / do card, arquivos da conversa, conversa inteira, itens do épico), promoção | — |
| B2 | GitHub: `GetFileAsync`/`SearchCodeAsync` no `IGitHubService`, captura (`GitHubCodeCapture`), MCP `prmake_github_*`, `ActingTools`, guarda aceita coderef do próprio caso, origem conversa no PUT pelo card | B1 |
| B3 | Recusa da resposta com citação sem fotografia; promoção no `CodeCitationGate` | B1 |
| B4 | `/clear` apaga arquivos + fotografias da conversa; `DELETE Epics/{n}` | B1 |
| B5 | Persona/prompt do perfil `management` (GitHub do PRMake), skills (ER primeiro, fotografia sempre, GitHub), `prmake-plan.sh coderef` sem mudança de contrato | B2 |
| F1 | Front: "Excluir épico" na Mesa (confirmação digitando o número), texto do `/clear`, citação sem fotografia como código simples | B4 (contrato) |
| Q1 | Testes de unidade (back/front), build | todas |
| Q2 | e2e local (banco isolado): clear apaga, excluir épico apaga tudo, recusa da resposta, guarda aceita coderef | Q1 |
