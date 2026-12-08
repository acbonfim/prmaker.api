# Consultas: codigo legado x revamp, Cognito e SQL Server (somente leitura)

Leia so a secao que precisa (`bash ~/.claude/skills/analisar-bug/scripts/ref.sh consultas <secao>`): localizar
codigo fora da Base Solvace (3a), Cognito (3b) ou o banco (3c).

### 3a. Localizar o codigo (legado x revamp) e foco no card

> **Onde o codigo pode estar — legado vs. revamp.** O Solvace tem dois mundos de codigo, e o bug pode
> estar em qualquer um:
> - **Legado — `edv-solvace`**: modulos **.NET Core** e **ASP Classic**. E o ponto de partida natural
>   (a API de integracoes `edv-solvace-api` tambem conta como legado nas buscas).
> - **Revamp — `revamp-<modulo>`**: reescrita dos modulos legados. **Cada modulo e um repositorio git
>   proprio** (micro-monolito, clean architecture: `Domain`/`Application`/`Infra.Data`/`API`), ex.:
>   `revamp-BOS`, `revamp-CIL`, `revamp-Complaint`, `revamp-ActionPlan`... Os **building blocks
>   compartilhados** vem como pacotes NuGet `Solvace.BuildingBlocks.*` (CodeArtifact) — o fonte deles nao
>   fica na maquina.
>
> **Onde estao na maquina (0048)**: cada pessoa clona onde quer. As pastas vem do **mapa da maquina**
> (`~/.prmake/repos.json`: nome do repositorio pelo remote → pasta), montado pela ferramenta das skills
> (`prmake-skills.sh repos scan`, sozinho na instalacao/atualizacao). O nome da pasta pode nao ser o do
> repositorio (ex.: `Solvace.Users` = `revamp-Users`) — use sempre o nome do repositorio:
> ```bash
> # repositorios da maquina (tipo, nome, branch atual, pasta) + ambiguos e sem clone
> bash ~/.claude/skills/analisar-bug/scripts/revamp-repos.sh list
>
> # pasta de um repositorio (aceita 'revamp-BOS', 'BOS' ou o nome da pasta)
> bash ~/.claude/skills/analisar-bug/scripts/revamp-repos.sh where BOS
>
> # buscar um padrao no codigo — escopo: all (default) | revamp | legacy | <repo>
> bash ~/.claude/skills/analisar-bug/scripts/revamp-repos.sh grep "NomeDaClasseOuMetodo" revamp
> bash ~/.claude/skills/analisar-bug/scripts/revamp-repos.sh grep "PhysicalLayout" BOS
> ```
> Ao achar o repositorio certo, use Grep/Glob/Read na **copia da master** dele (`M=$(revamp-repos.sh master <repo>)` —
> `git fetch` + copia so de leitura em `origin/master`, 0067) para aprofundar; o clone (`where`) pode estar em outra
> branch. `grep <padrao> <repo>` ja busca na copia da master; `all/legacy/revamp` busca nos clones (so para achar o repo).
> Diga na analise **em qual repo/mundo** (legado ou revamp-<modulo>) esta o codigo.
>
> **Repositorio fora do mapa ou com mais de um clone** (`where` sai com 2 ou 3; `branches` com 4): nao
> procure pela home inteira nem siga sem o codigo. Pergunte ao usuario em que pasta esta o clone (no
> modo executor, `ask`/`block` no plano; no terminal, no chat) e fixe:
> `bash ~/.claude/skills/.prmake/prmake-skills.sh repos set <repo> <pasta>` (valida o remote). Se ele nao tiver o
> repositorio clonado, peca para clonar e rodar `prmake-skills.sh repos scan`. So siga sem o codigo se ele
> disser explicitamente que pode — e diga isso na analise. Variaveis `EDV_SOLVACE_DIR` e `REVAMP_DIR`
> continuam valendo por cima do mapa.

> **Foco no bug do card (regra padrao).** Cada card e um ticket aberto pelo cliente, e tratamos
> **somente ele**. As sugestoes de solucao (correcao de dados, scripts, mudanca de codigo) miram
> **apenas o caso relatado**: o usuario, o registro ou o fluxo do ticket. Se a investigacao mostrar
> outros usuarios/registros com o mesmo problema, ou uma falha mais ampla, **apenas avise**, numa
> nota curta separada, sem propor correcao em lote nem transformar isso no foco da analise. Scripts
> de correcao cobrem so o caso do card.

### 3b. Consultar o AWS Cognito (quando o bug envolve um usuario/ambiente)

Plano: etapa `consultar-ambiente` (se nao for necessaria, `step ... cancelled "Nao necessario: <motivo>"`).
Salve as saidas das consultas (resumidas, sem PII desnecessaria) em `$CARD_DIR/dados/` e rode `sync`.
Muitos bugs dependem do **estado do usuario ou do ambiente** (usuario desabilitado, e-mail nao
verificado, status `FORCE_CHANGE_PASSWORD`, grupos/roles, atributo `custom:environment`). Use o script
`cognito-query.sh` para trazer esse contexto para a analise. Descubra o **ambiente/tenant** e o
**e-mail/username** do usuario a partir dos repro steps (ou peca ao usuario).

> **Quando falta o e-mail/identificador exato — busque por pedacos do nome.** Nao fique "chutando"
> e-mails inteiros. O jeito confiavel de descobrir o identificador e buscar por **fragmento do nome**,
> quebrando em pedacos pequenos (comece pelo **sobrenome**, que costuma ser mais distintivo, ou por um
> trecho incomum). Isso resolve nomes com apostrofo/acentos/prefixos (ex.: "O'Keefe" -> buscar `Keefe`;
> e-mail real era `Phil.OKeefe@...`, nao `Philip.OKeefe@...`).
> - **No banco (mais eficaz, substring real):** `TB_WCM_USER` com `LIKE` — via `sql-query.sh` (passo 3c,
>   somente leitura). Ex.: `SELECT TOP 50 USER_ID, USER_FULLNAME, USERNAME, EMAIL, SSO_ID, SSO_USERNAME,
>   ACTIVE, LAST_SITE_ID FROM TB_WCM_USER WHERE USER_FULLNAME LIKE '%Keefe%'`. Do resultado tira o
>   **e-mail / SSO_USERNAME / SSO_ID** exatos para entao consultar o Cognito com precisao.
> - **No Cognito (apenas prefixo):** o filtro do `list-users` so aceita **igualdade e prefixo** (`^=`),
>   nao substring — entao serve para prefixo de nome/e-mail (`family_name ^= "..."`), mas para nome com
>   apostrofo/parcial o `LIKE` no banco e mais garantido.

```bash
# achar o pool de um ambiente (aceita substring; sem filtro = todos)
bash ~/.claude/skills/analisar-bug/scripts/cognito-query.sh pools takeda

# consultar um usuario por e-mail (ou username) no pool do ambiente:
# retorna Username, UserStatus, Enabled, datas, Groups e Attributes (incl. custom:*)
bash ~/.claude/skills/analisar-bug/scripts/cognito-query.sh user takeda usuario@cliente.com

# listar grupos/roles do usuario
bash ~/.claude/skills/analisar-bug/scripts/cognito-query.sh groups takeda <username>

# so o UserPoolId resolvido para o ambiente
bash ~/.claude/skills/analisar-bug/scripts/cognito-query.sh pool-id takeda
```

O script resolve o pool pelo **nome exato** do ambiente; se nao houver exato, tenta substring unico
(se ambiguo, lista candidatos). A lista de pools fica em cache por 24 h (`~/.prmake/cache`; ambiente novo relista
sozinho, `pools <filtro> --refresh` forca): nao rode `pools` antes do `user`/`groups` — eles ja resolvem o pool. Requer AWS CLI autenticado (HTTP/erro de credencial = rode
`aws sso login`/configure o profile). Estas consultas sao **somente leitura**. Trate os dados do
usuario como sensiveis (PII): use o que for relevante para a analise e evite despejar dados pessoais
desnecessarios na timeline.

### 3c. Consultar o banco SQL Server (quando o bug depende de dados)
Quando a causa provavel envolve **estado dos dados** (registro faltando, flag/status inesperado,
inconsistencia, config por tenant, usuario/planta/area), consulte o banco em **modo somente leitura** com
`sql-query.sh`.

**1. Teste o acesso cedo** — logo que souber o host/banco do cliente, antes de investigar a fundo (assim a falta de
VPN/permissao aparece no comeco, nao no fim):
```bash
bash ~/.claude/skills/analisar-bug/scripts/sql-query.sh --host prod -d <database> --ping
```
Exit 0 = ok · 2 = sem conexao (**VPN desligada**, o mais comum) · 3 = login recusado (credencial) · 4 = **sem
credencial** nesta maquina (nenhum `~/.claude/sqlserver-credentials.json` ou nenhum servidor com aquele alias). O
`contexto` ja mostra no inicio quais servidores tem credencial (`=== ACESSO AOS BANCOS DOS CLIENTES`). **O Claude Code barrou o comando** (permissao/auto mode) = falta a regra de
permissao: a autorizacao dada no PRMake nao vale para o Claude Code. Em qualquer falha:
`bash $PLAN block <card> consultar-ambiente "<o que fazer>"` — ex.: "Ligar a VPN e clicar em *Ja resolvi*", "Liberar
no Claude Code a regra `Bash(bash ~/.claude/skills/analisar-bug/scripts/sql-query.sh:*)` (ou rodar
`bash ~/.claude/skills/.prmake/prmake-skills.sh permissions`) e clicar em *Ja resolvi*", sempre com a alternativa
"ou rode `scripts/00_<card>_consulta.sql` e cole o resultado num comentario do plano". Diga o mesmo no chat e rode o vigia.

**Sem credencial (exit 4) — diga claramente e oriente com seguranca.** No chat, sem rodeios: "**Estou sem acesso ao
banco do cliente <cliente>** (nao ha credencial de leitura para o servidor <alias> nesta maquina) — sem isso a analise
fica parada". Oriente:
1. Pegar a credencial pelo canal oficial (gestor/infra, cofre de senhas) — de preferencia um usuario somente leitura.
2. **Pela tela (0109)**: na maquina dele, **PRMake → Meus acessos → Bancos** → cadastrar o servidor (alias, host,
   usuario, senha) e **Testar** — a senha vai da tela direto para o executor daquela maquina e fica so nela
   (`~/.claude/sqlserver-credentials.json`, acesso restrito); nunca passa pelo PRMake. **Ou no terminal dele, fora do
   chat**: `bash ~/.claude/skills/.prmake/prmake-skills.sh db-credentials` — pergunta o servidor, o usuario e a senha
   (sem eco), grava no mesmo arquivo e testa a conexao. Voce **nao** roda esse comando (ele recusa sem terminal
   interativo, de proposito) e **nao** le o arquivo.
3. Clicar em *Ja resolvi* no PRMake (ou avisar no chat) — e voce testa com `--ping` de novo.
Junte isso no `block` da `consultar-ambiente`. **Nunca peca a senha no chat, nem num comentario do PRMake.** Se o
usuario colar uma senha na conversa: nao a use, nao a grave em arquivo e nao a repita; diga que ela ficou exposta,
que o certo e trocar e cadastrar em Meus acessos (ou pelo comando acima). Para ver o que esta configurado sem senhas:
`prmake-skills.sh db-credentials list`.

**2. Consulte** — sempre com o **caminho literal** e **num comando so** (sem pipe, `&&`, `;` ou variavel antes): e
assim que a regra de permissao do Claude Code casa e a consulta roda sem prompt. SQL com mais de uma linha vai em
arquivo (`-f`), salvo em `$CARD_DIR/scripts/00_<card>_consulta-<assunto>.sql` (o usuario tambem consegue rodar e colar o
resultado). Essas consultas **somente leitura** sao os scripts do plano de **analise** (0050) — com um comentario no
topo dizendo o que mostraram; script que altera dados vai so no plano de correcao:
```bash
# aliases de host: prod | prod3 | prod4 (ou o hostname RDS completo)
bash ~/.claude/skills/analisar-bug/scripts/sql-query.sh --host prod3 -d <database> -q "SELECT TOP 20 Id, Name, Status FROM dbo.SomeTable WHERE ..."
bash ~/.claude/skills/analisar-bug/scripts/sql-query.sh --host prod -d <database> -f <card-dir>/scripts/00_<card>_consulta_somente_leitura.sql
```

Opcoes: `-d/--database` (default `master`), `--max-rows` (default 1000), `--timeout` (s), `--json`, `--ping`.

**3. Sem o banco, a analise nao fecha.** Se a hipotese depende de dados (o que confirma a causa ou decide a solucao
esta no banco), a etapa `consultar-ambiente` **nao pode ser cancelada** e a analise **nao pode ser concluida** nem
virar plano de correcao com a verificacao empurrada para depois (ex.: uma etapa `confirmar-dados` na correcao): a
etapa fica `block`eada esperando o usuario. So siga sem o banco se o usuario responder **explicitamente** que e para
seguir assim (`ask` com as opcoes "Vou liberar o acesso" / "Seguir sem o banco") — e entao a analise diz, na secao
**Banco de dados**, que nao foi consultado e o que ficou como hipotese.

**Garantias de somente-leitura (nao contornar):**
- Apenas statements que comecam com `SELECT`/`WITH` sao aceitos; qualquer `INSERT/UPDATE/DELETE/
  MERGE/DROP/ALTER/CREATE/TRUNCATE/EXEC/INTO/sp_*/xp_*` (etc.) e **recusado** antes de conectar
  (comentarios sao removidos, entao nao da para esconder keyword em `--`/`/* */`).
- A execucao roda em transacao com `autocommit` desligado e **sempre faz ROLLBACK** — nada e
  persistido mesmo que algo escape da validacao.
- Isolamento `READ UNCOMMITTED` para nao bloquear a producao.

**Nunca** tente escrever no banco por esta skill — se precisar de escrita, isso e responsabilidade do
usuario por outra via. Trate os dados retornados como sensiveis; leve para a timeline so o que for
relevante para explicar o bug (sem PII desnecessaria).

### 3d. Consultar o Sentry (modulo revamp com erro relatado)

Os modulos revamp mandam os erros para o Sentry: as APIs e lambdas .NET e os apps Angular (`lib-shared-core`, com replay).
O legado quase nao usa. O PRMake le o Sentry **com o token pessoal de quem pediu** e **so le**, nunca grava la.
Sem integracao, a ferramenta avisa: conclua a `consultar-sentry` com "Sentry nao consultado (sem integracao)" e siga.
Nunca peca o token no chat.

**Etapa propria:** `consultar-sentry` (sub-tarefa `sentry`), logo depois de `consultar-base` e antes de
`investigar-codigo` — o stacktrace aponta onde olhar. Sem caso para o Sentry: `step ... cancelled "Nao necessario: <motivo>"`.

**Quando consultar.** O modulo do card e revamp (decidido no passo 3a) **e** o relato e de erro: excecao, 500, "erro ao
salvar/carregar", tela em branco ou que trava, mensagem tecnica no print. Nao consulte quando:
- o caso e so de dados ou configuracao (o banco responde);
- o modulo e legado;
- o card e uma pergunta ou pedido de melhoria.

**Como consultar (etapa `consultar-sentry`, com teto):**
1. Antes, faca um `prmake_log` (kind `progress`): "Sentry: <modulo>, <ambiente>, <periodo>, procurando <termo>".
2. Busque com `prmake_sentry_issues(card, module=<repo ou chave da Base, ex. revamp-bos>, environment=<ambiente do
   card: dev|qa|sandboxefeso|sandboxrt|edge|demo|prod>, from=<dia do relato -1>, to=<dia do relato +1>, query=<termo
   curto>)`:
   - o termo curto e o texto do erro, o endpoint/rota ou o nome da tela;
   - sem termo, vem o padrao `is:unresolved`;
   - para incluir as resolvidas, informe `query`.
3. Janela: comece no dia do relato ±1 dia; vazio → amplie para 7 e depois 30 dias (o PRMake corta em 30 — card
   79047) e tente tambem o termo da rota/tela. So depois disso "sem ocorrencias no periodo".
4. Escolha a issue que casa com o relato (titulo, rota, horario) e leia `prmake_sentry_issue(card, issue)`:
   - excecao;
   - frames do nosso codigo;
   - requisicao;
   - tags de onde/quem;
   - 1a/ultima vez.
5. Para saber se afeta outros clientes/ambientes ou se continua depois do deploy, use `prmake_sentry_events(card, issue,
   query=..., environment=...)`.
   **Logs antes do erro**: o Sentry guarda, em cada evento, os logs do `ILogger` e as chamadas HTTP que vieram antes (breadcrumbs).
   Para o caminho que levou ao erro, `prmake_sentry_issue(card, issue, eventId=<Evento da tabela de eventos>, breadcrumbs=60)`
   — de preferencia um evento do cliente do card.
6. Veio vazio → registre "Sentry sem ocorrencias no periodo (<projetos>, <ambiente>, <periodo>)". **Nao amplie a janela nem
   repita com variacoes do termo.** Ausencia no Sentry nao prova que o erro nao existe: pode ser 4xx tratado, erro
   de dados ou do legado.

**O que citar na analise:**
- Na etapa `consultar-sentry`, uma tabela **Issue | O que diz | Ambiente | Eventos/usuarios | 1a/ultima vez**.
- Na causa raiz, o frame do nosso codigo. **Confirme no codigo** com a fotografia `coderef` antes de citar a linha: o
  frame do Sentry e da release que rodou, nao da master.
- Grave o link da issue no card: `prmake_link(card, key="consultar-sentry", url=<link>, title="Sentry <shortId>",
  kind="other")`.
- Diga "desde quando" (1a vez, primeira release) e "quantos/quais clientes" (tags `url`/host). Isso ajuda a
  classificar o bug (regressao de release? so um cliente?).
- Sem PII: o PRMake ja mascara e-mail/token. Nao copie corpo de requisicao nem dados do cliente para a Timeline.

**Conferir depois do deploy (sub-tarefa `sentry`, `mode=verify`; etapa `conferir-sentry` da correcao).** Vale para modulo
revamp cuja analise citou uma issue do Sentry, principalmente bug de producao. Fica depois de `mapear-deploy-aws`.
1. Veja no retrato da AWS (`prmake_aws_status(card)`) quando o deploy chegou ao ambiente e qual release subiu.
2. Liste os eventos daquele ambiente desde o deploy: `prmake_sentry_events(card, issue, environment=<ambiente>, from=<deploy>)`.
3. Conclua pelo que achou:
   - **sem eventos novos** → "Sem eventos desde <data> na release <x> (olhado ate <agora>)". Se houve pouco uso desde o deploy,
     diga isso; a falta de eventos nao prova sozinha a correcao;
   - **com eventos da release nova** → falhe a etapa com o evento (data, cliente, frame). E o desvio "O erro continua no Sentry
     depois do deploy": etapa pedida antes do fechamento, sem fechar o card como resolvido.
4. **Nunca trava o plano.** Deploy que ainda nao chegou ao ambiente → `wait` com o motivo, ou agende (`prmake_work_schedule`).
