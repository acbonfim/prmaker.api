# 0135 — Uso real em tela × uso por fora

Pedido (2026-12-11): "quero que ajuste a tela de uso do prmake. Quero que so contabilize que o usuario esta online, se de
fato ele estiver fazendo acoes em tela. Quem esta usando por fora (executor, api ou mcp), vamos registrar o uso mas num
local separado por aba, para usos em tela e uso por fora. Dai o online agora e data de ultimo acesso, vai contabilizar
acesso real e nao chamadas externas."

Caso real: uma pessoa com a aba aberta e parada aparecia em "Online agora" como "Executando: Vpn (carregando) · sem
interação há 4 h"; a última atividade andava com as chamadas automáticas da tela (GET Vpn, POST Azure/cards/summary).
