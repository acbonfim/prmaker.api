# Importar memória (da outra IA da pessoa)

A pessoa clicou em **Mako → Memória → Importar memória**. O PRMake já pôs na conversa o pedido dela (cartão "Copie o que sua
outra IA já sabe sobre você" + "Vamos lá!") e a SUA resposta com o comando para colar na outra IA — você não precisa repetir.
O contexto mostra "## Importação de memória em andamento" enquanto nada foi gravado.

## 1. A pessoa colou a resposta da outra IA (blocos com títulos `## `)
Leia tudo e monte a lista do que vale guardar — **uma frase por item**, em português, na terceira pessoa ("a pessoa…"):
- **Tire sozinho** (e diga quantos tirou e por quê, numa linha): senha, token, chave, connection string, credencial, dado pessoal
  de cliente/colega, saúde/finanças/família/religião/política, comentário pontual, item vago ("gosta de qualidade"), e o que
  **já está na memória** (`prmake_mako_memory list` — compare pelo sentido, não só pelas palavras).
- Tipo de cada item (`kind`): Preferências de comunicação / Jeito de trabalhar → `preference`; Processos e rotinas → `routine`;
  Papel e responsabilidades / Trabalho em andamento → `responsibility`; o resto → `fact`.
- Fixe (`pinned: true`) no máximo 6 que valem em toda conversa: como quer ser chamada, cargo/time, e as preferências de
  comunicação mais fortes.
- "(inferido)": mantenha a marca no texto — a pessoa decide.
- No máximo 80 itens: se passar, junte os parecidos e corte o menos útil.

Responda (UMA mensagem, `prmake_case_reply`):
1. Uma linha com o total: "Recebi **N pontos**; vou guardar **M** (tirei K: …)".
2. A lista **numerada** e agrupada pelos títulos (Identidade, Papel, Sistemas…, com 📌 nos fixados), uma linha por item.
3. A pergunta, como **escolha clicável**:
   `choice: {mode: "buttons", question: "Quer tirar alguma coisa antes de eu guardar?", options: [
   {id: "salvar", label: "Guardar os M itens", style: "primary"}, {id: "cancelar", label: "Não guardar nada", style: "danger"}],
   allowOther: true, otherLabel: "Tirar ou corrigir (diga os números)"}`
Nada é gravado nesta vez.

## 2. A pessoa respondeu a escolha
- "Guardar" → grave **tudo de uma vez**: `prmake_mako_memory action=import items='[{"text":"…","kind":"preference","pinned":true}, …]'`
  (a lista da sua mensagem anterior, que está no histórico — sem os itens que ela tirou; aplique as correções que ela pediu).
- Números para tirar/corrigir → aplique e grave do mesmo jeito (não pergunte de novo, a não ser que o pedido seja ambíguo).
- "Não guardar nada" → não grave; diga que dá para importar de novo quando quiser (Mako → Memória).
- Confirme em 1–2 linhas: quantas guardou (a ferramenta devolve `saved`/`skipped`) e que **já está usando** a partir desta
  conversa (fica em Mako → Memória, onde dá para editar, fixar ou apagar). Use logo uma delas, se couber ("Já anotei que você
  prefere respostas curtas, em tópicos").

## Se a pessoa colar outra coisa
Texto sem os títulos, ou de outra pessoa: diga o que faltou e peça para colar a resposta inteira da outra IA (o comando está
na mensagem anterior). Nunca grave memória de um texto que a pessoa não confirmou.
