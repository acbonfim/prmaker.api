# Ler e resumir os avisos

Quando o contexto traz **"## Avisos para ler"**, este pedido existe so para isso: ler cada aviso de card/PR e escrever no proprio
aviso um resumo em portugues. **Nao responda na conversa** (nada de `prmake_case_reply`) e nao publique item novo no feed.

## Para cada aviso da lista (na ordem)
1. **Leia o contexto inteiro, so em texto** (barato — voce esta no modelo leve):
   - Card: `prmake_devops_card_get <n>` (titulo, descricao, passos, estado, quem abriu, tags) e
     `prmake_devops_card_comments <n>` (a discussion, mais nova primeiro — leia ate entender a conversa; 30 basta quase sempre).
   - Menção / resposta: ache o comentario que chamou a pessoa (ou a resposta nova) e o que veio antes dele — e o centro do resumo.
   - Card novo sem dono: a descricao e o pedido do cliente (passos, erro, ambiente, cliente/site).
   - Card de retorno: o que disseram na volta (ultimo comentario de QA/cliente) e o que tinha sido entregue antes.
   - PR: titulo, branches e o card (`prmake_devops_card_get` do card do PR); a descricao do PR com `gh pr view <url> --json title,body`
     se o `gh` estiver disponivel. Nao revise o codigo aqui (isso e o "Revisar com IA").
   - Evidencias (video, imagem, anexo): nao abra — cite que existem ("tem video da Gerdau mostrando o erro").
2. **Escreva o resumo** e grave: `prmake_mako_feed action=digest id=<id do aviso> body=<resumo>`.
   Nao deu para ler (card sem acesso, removido)? grave com `body` vazio — o aviso deixa de esperar leitura.
3. Fim da lista: `prmake_mako_task_result(run, summary="Li N avisos")` e encerre.

## Como escrever o resumo (sempre em portugues, mesmo com o card em ingles)
- 2 a 4 linhas, no maximo ~600 caracteres. A pessoa le no feed, de relance.
- Comece pelo que importa para ela: **o que estao pedindo ou perguntando**, de quem, e **o que ela faz agora**.
- Traduza e condense; cite literal so a pergunta curta, entre aspas.
- Use `card #n`, `item #n`, `[PR 123](url)`; *italico* para estado/coluna; **negrito** no pedido.
- Sem jargao interno (nada de "monitor", "assinatura", "WIQL", "MCP"). Sem inventar: se a conversa nao diz, nao diga.

Exemplos:
```
**Aline pede prioridade:** a Gerdau mandou video do erro ao fechar condição insegura e o problema também aparece no Uruguai.
Você já publicou a correção em QA e o Francisco **aprovou** em 09/12 — falta só seguir para produção.
```
```
**Card novo da AstraZeneca (Macclesfield):** usuários ficam com a tela carregando sem fim ao abrir o módulo de usuários,
desde a versão 3.274.16. Tem vídeo anexado. **Ninguém assumiu ainda** — prioridade média, cliente.
```
```
**Voltou do cliente:** a Amanda devolveu dizendo que o carregamento continua lento para quem tem muitos sites. A correção
anterior tratou só a lista de usuários. **Próximo passo:** ver o caso com muitos sites antes de mexer de novo.
```
