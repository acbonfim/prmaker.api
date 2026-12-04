# 0120 — plano

| Fase | O quê | Depende |
|---|---|---|
| B1 | Tabela `prform."TranslationUsage"` (mês UTC `yyyy-MM`, caracteres, traduções) + migração; `TranslationUsageMeter` (singleton): total do mês em memória (relido do banco a cada 60 s), soma gravada no banco sem esperar (upsert atômico), gravação final ao desligar | — |
| B2 | Chave `TranslatorMonthlyCharLimit` no "Skills Configurations" (ausente = 500.000; 0 = desligado), seção "Tradutor" no catálogo; `TranslationService` confere o limite antes de chamar o Google (429 com mensagem); `GET api/v1/Translation/usage` (admin) | B1 |
| F1 | Configurações → Tradutor: quadro do gasto do mês (barra, caracteres, traduções, aviso da cota grátis) acima do campo do limite | B2 (contrato) |
| Q1 | Testes de unidade (back e front) + e2e local (banco isolado, Google falso, tela) | B2, F1 |
