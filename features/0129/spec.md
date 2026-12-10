# 0129 — Importar memória para o Mako + cartão do pedido

Pedido (2026-12-10): migrar o que a IA antiga da pessoa sabe sobre ela para a memória do Mako.

1. Mako → Memória: botão **Importar memória**.
2. O botão gera um "super prompt" (adaptado ao uso profissional: papel, sistemas/módulos/clientes, ferramentas e acessos, trabalho
   em andamento, dúvidas recorrentes, processos, pessoas, comunicação, jeito de trabalhar — nunca credenciais nem dado sensível).
3. Leva para a Conversa: a pessoa aparece "pedindo" com o **cartão do pedido** (ícone, título, subtítulo) e "Vamos lá!" — o mesmo
   cartão em TODO pedido feito por botão (Vamos lá!/Discutir do feed, aceitar sugestão, conferir permissões…).
4–5. O Mako responde na hora (sem IA) com a orientação e o comando num bloco Markdown com o botão **Copiar**.
6. A pessoa cola a resposta da outra IA; o Mako resume (total de pontos, o que vai guardar, o que tirou) e pergunta, com escolha
   clicável, se quer tirar algo antes.
7. Grava tudo de uma vez (`prmake_mako_memory action=import`, origem "import", até 80, sem repetidos, até 6 fixadas) e passa a
   considerar na hora (as fixadas entram em todo pedido; o resto por relevância).
