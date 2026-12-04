# 0120 — limite mensal do tradutor nas Configurações

Pedido (2026-12-04): o limite de uso do tradutor da barra (0119) fica no PRMake, não no Google Cloud.

1. Configurações → **Tradutor**: limite de caracteres por mês (padrão 500.000 = a cota grátis do Google; 0 = tradutor
   desligado), editável por administrador sem deploy.
2. A mesma seção mostra o gasto do mês: caracteres e traduções, com a porcentagem do limite.
3. O servidor soma os caracteres enviados ao Google (tradução repetida que sai do cache não conta) num total por mês
   guardado no banco (várias instâncias, reinícios). Ao chegar no limite o tradutor avisa e para até o mês seguinte ou
   até um administrador aumentar.
4. Não deixar a tradução mais lenta.
