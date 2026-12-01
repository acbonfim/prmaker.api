# 0115 — Código citado na conversa: engenharia reversa primeiro, fotografia sempre, GitHub online e limpeza

Pedido do usuário (2026-12-01), a partir da conversa do especialista do épico #1092 (E1092): o especialista listou
código (`lpp-tab-office.component.ts:43-52`, `lup_popup_incluir_anexo_upload.asp:13`…), mas ao abrir o link a tela
dizia "Sem fotografia".

> 1. Pq nao salvamos snapshot para mostrar ao usuario
> 2. De onde ele esta lendo esse codigo? Visto que gestores nao tem o codigo clonado na maquina

Diagnóstico:
- A fotografia (0075) só é gravada quando a skill manda (análise, correção, proposta de código do especialista do card).
  O especialista de gestão não tem essa instrução e o especialista do card só fotografa código que muda. O front
  transforma todo `caminho:linhas` em link e, sem fotografia no caso, mostra "Sem fotografia".
- O especialista roda no executor de quem pediu (78723). Perfil `dev` lê os clones locais; perfil `management` hoje é
  proibido de usar git/código e responde só pela Base Solvace.

Sugestões aceitas e complementos do usuário:

> na verdade eu gostei das sugestoes mas quero complementar:
>
> 1. Buscar na engenharia reversa eh prioridade, antes mesmo de buscar no codigo.
> 2. Usuarios com perfil de gestao tambem tem acesso ao git, entao caso ele tenha o github configurado no prmake, busca
>    online com as apis do github.
> 3. Ao limpar uma conversa, deletar um epico, deletar os assets que foram gerados nessa conversa, e isso inclui as
>    fotografias de codigo. Nao faz sentido manter uma fotografia de codigo em um lugar que foi excluido.

## Requisitos

R1. **Engenharia reversa primeiro** (especialista do caso, de gestão e do PRMake): para regra, tela, fluxo, validação ou
    "onde está", a resposta parte da Base Solvace (`prmake_base_search` → `prmake_base_get`) e cita os itens (UC-…,
    RN-…). Código só para confirmar o `Onde:` do item ou quando a Base não responde.

R2. **Todo código citado na conversa tem fotografia.** Antes de citar um trecho, o especialista grava a fotografia no
    caso (card ou `E<n>`) e cita `[caminho:linhas](ref:<id>)`. Quem lê a conversa — inclusive quem não tem o código —
    abre o trecho no popover.

R3. **Perfil de gestão lê código pelo GitHub do PRMake.** Sem clone local, o especialista busca e lê código online
    pelas APIs do GitHub com a integração GitHub da pessoa no PRMake (Minhas integrações), e a fotografia é capturada
    pelo servidor a partir do GitHub. Sem GitHub configurado: responde pela Base e diz como configurar.
    Banco do cliente e CLI da AWS continuam fora do perfil de gestão.

R4. **Limpar a conversa (`/clear`) e excluir o épico apagam o que a conversa gerou**, incluindo as fotografias de código
    do caso. Nada de fotografia/arquivo órfão de uma conversa ou épico que não existe mais.

R5. **Citação sem fotografia** (mensagens antigas) deixa de parecer link quebrado: texto de código discreto, com a
    explicação no title.
