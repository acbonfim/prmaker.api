# 0127 — Redesign do PRMake no kit do Mako (POC)

Pedido (2026-12-10), nas palavras do usuário:

1. Redesenho do chat com especialistas (todos): todos recebem o desenho do chat com o Mako — animações, desenho, dinâmica e
   stream de texto e respostas em tempo real.
2. Rever as fontes: em monitores com baixa densidade de pixels alguns textos ficam serrilhados. Levar a solução do Mako
   (fontes, tamanhos e cores) para todas as telas.
3. Replicar as abas do chat com o Mako para o resto da aplicação (abas da Bancada e da Gestão).
4. Aplicar o design kit do Mako nas outras telas: bonito, organizado, cores com cara de aplicação nova, botões grandes e bem
   posicionados, fontes no tamanho ideal.
5. Tema claro/escuro: o claro com sobreposição de cores puxadas para o claro, sem ser branco — um pouco menos escuro que o atual.
6. Rever alinhamento, ocultar botões pouco usados num botão que abre um popover com as ações.
7. Rever o design system da Bancada e da Gestão: otimizar espaço, o usuário não se perde e tem à mão o que precisa.
8. Abas abertas: arrastar e soltar para reordenar; deixar claro qual está selecionada (hoje, com card "aguardando você", não dá).
9. Início com o feed do Mako, numa disposição para a tela larga; remover o aviso da tela de Pull Request desativada.
10. Atalhos rápidos no topo, ~100px depois do menu: Abrir na Bancada (número do card → Bancada), Pergunta rápida na Base
    Solvace (abre a Base já processando), Consultar card (abre o modal do card).

Entrega desta etapa: **POC num worktree + prints de todas as telas** para revisão. Depois da revisão, aplica-se o redesign.
