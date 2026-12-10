# 0127 — Plano (POC → redesign)

Fase atual: **POC** só no front (`prform-app-0127`, branch `feature/0127`), sem backend novo. Prints no harness local.

| Fase | O quê | Onde |
|---|---|---|
| F1 | Design system: tokens `--ds-*` (escuro + claro suave), Inter 400–800 + JetBrains Mono, Material M3 `theme-type: color-scheme` (roxo), PrimeNG por `.ds-dark`, peças `.ds-seg/.ds-hero/.ds-card/.ds-chip/.ds-tile/.ds-btn/.ds-pop` | `src/styles/_ds.scss`, `styles.scss`, `index.html` |
| F2 | Tema claro/escuro: `ThemeService` (`prmake.theme`, data-theme no `<html>`, sem piscar), codemod das cores fixas → `var(--lt-<hex>, #hex)` + mapa gerado do tema claro, `rgba(255,255,255,a)` → `rgb(var(--ink-rgb) / a)` | `services/theme.service.ts`, `styles/_ds-light-map.scss` (175 arquivos tocados só nas cores) |
| F3 | Topo: marca, atalhos rápidos (Abrir na Bancada, Perguntar à Base, Consultar card — Alt+B/P/K), tema no topo e no menu do usuário | `components/quick-actions`, `top-menu` |
| F4 | Abas abertas: pílulas, ativa inconfundível (contorno roxo + barra), "aguardando você" só como ponto pulsando + selo, arrastar e soltar (cdk) | `tab-bar`, `TabsService.move` |
| F5 | Chats de todos os especialistas no desenho do Mako: robozinho animado por especialista (caso/gestão/PRMake), cabeçalho herói, bolhas 14px, compositor em pílula, texto "escorrendo" entre as fotografias do rascunho | `case-chat/*` |
| F6 | Bancada: cartão herói (card + etiquetas + Card/Linha do tempo/PRs), "⋯ Mais ações" (detalhes, DevOps, ajuda), abas em pílula, itens em cartões | `workbench`, `pr-info-card`, `work-item-list` |
| F7 | Mesa de gestão: épico herói, trilho em cartão, abas em pílula | `desk` |
| F8 | Início: feed do Mako em grade larga (resumo do dia, destaques, feed + cards da Bancada); sai o aviso da tela de PR | `home` |
| Q1 | Prints antes × depois, escuro × claro, 1600×1000 DPR 1 (baixa densidade) e celular | `.t0127` |

Depois da revisão do usuário: ajustes pedidos → testes (`ng test`) → PR do front.
