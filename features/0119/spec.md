# 0119 — Tradutor na barra do topo

Pedido do usuário (2026-12-03): ao lado do sino, outras ferramentas — começando por um tradutor rápido.

1. Botão na barra do topo com o símbolo de tradução e dica ("Traduzir").
2. Clique abre um popover para digitar ou colar o texto.
3. Idioma de origem detectado automaticamente; a pessoa pode trocar a origem e o destino.
4. Ao abrir, se há um texto copiado recentemente, sugerir com botão: Traduzir "…parte do texto copiado…".
5. Rápido, bem rápido.

Decisão (2026-12-03): **Google Cloud Translation** (tradução automática dedicada, não IA de conversa) chamado pela API do
PRMake com a conta de serviço do Cloud Run — sem chave nova, sem custo de IA da pessoa. 500 mil caracteres/mês grátis,
depois US$ 20 por milhão. Descartados: IA de conversa (lenta, cobra a chave pessoal), tradutor embutido do Chrome (só
Chrome desktop), DeepL (conta e chave novas), tradução por regras (ruim).
