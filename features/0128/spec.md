# 0128 — Leitor de evidências (vídeos, imagens e arquivos grandes viram texto)

Pedido do usuário (2026-12-10):

> Hoje o PRMake não aceita ler anexos dos cards com mais de 10 MB. Para evitar ficarmos salvando arquivos grandes, eu
> quero que você configure um agente com harness especialista em abrir esses vídeos, imagens e evidências, e ele vai
> consultar o maior número de detalhes possíveis dessas evidências e retornar todo esse detalhamento como texto,
> independente do tamanho do anexo. Então quero que quando você for analisar um card, seja bug ou US, você saiba levantar
> esse agente com essa especialidade e capturar o máximo de informação e anexar na análise. Monte um prompt bem robusto
> com tudo que esse agente deve ter. Atualize as skills e o PRMake.

## Como é hoje

- A importação de evidências (0076) baixa cada anexo/print do card no DevOps para os arquivos do plano (`bytea`, 10 MB por
  arquivo, 50 MB por plano). Passou disso → só aparece na resposta como `too-large`/`plan-limit` ("abra no DevOps") e
  some: não fica registrado, o portão de `montar-analise` não cobra, a análise não lê.
- Vídeo, áudio e compactado (mesmo pequenos) entram como "não legíveis": a skill diz "não abri" e o portão ignora.

## Decisões

- **Arquivo grande não é guardado.** Evidência maior que o limite (ou que estouraria o limite do plano) vira um registro
  **remoto**: número `#n`, nome, origem, tamanho original — sem o conteúdo. O original continua no DevOps.
- **Leitura = texto.** O que o leitor de evidências extrai vira a **leitura** da evidência: um arquivo markdown do plano
  (`<nome>.leitura.md`, ligado à evidência), aberto no visualizador de sempre, citado na análise e cobrado pelo portão.
  Texto não tem limite prático (é texto; o limite de 10 MB por arquivo continua valendo para ele).
- **Precisa de leitura** (portão de `montar-analise`): evidência remota, vídeo, áudio e compactado. As legíveis pequenas
  (imagem, PDF, texto, Office) seguem como hoje (abrir com `prmake_attachment`); a skill pode mandar uma delas ao leitor
  quando for densa (PDF grande, log enorme, print de tela cheia de texto).
- **O arquivo original passa direto, sem ficar guardado**: `GET ExecutionPlan/card/{card}/evidence/{n}/source` devolve o
  conteúdo em streaming — do banco, se guardado; do DevOps (com a integração de quem chama), se remoto. A máquina do
  executor baixa numa pasta temporária, o leitor trabalha e apaga.
- **Agente "leitor-de-evidencias"**: skill própria (`skills/leitor-de-evidencias/`, com o harness em `scripts/ev.sh`) +
  definição de subagente instalada em `~/.claude/agents/` pelo instalador das skills. A análise (bug e US) levanta um
  leitor por evidência que precisa (em paralelo, até 4) e cada um devolve a leitura completa, já gravada no PRMake.
  Modelo do leitor configurável (`EvidenceReaderModel`, padrão `sonnet`) nas Skills Configurations.
- **Harness**: ffprobe/ffmpeg (quadros por mudança de cena + intervalo, com o tempo no nome; folhas de contato; recortes em
  alta para ler texto; áudio separado e transcrito quando houver `whisper`), imagem gigante em mosaico de recortes, PDF por
  páginas, compactado aberto e cada arquivo lido, log/HAR enormes resumidos (erros, requisições com falha, tempos),
  Office/e-mail pelo `evidence-text.py`. Sem ffmpeg na máquina: o leitor diz o que não deu e o `doctor` mostra como instalar.
- **Na análise**: a seção *Evidências do card* traz, para cada evidência, o resumo do que a leitura achou (com os tempos do
  vídeo) e aponta a leitura completa (`#n`).
- Fora do escopo: evidências importadas para os **itens de trabalho** (0089) continuam como hoje.
