# 0120 — status

| Fase | Status | Notas |
|---|---|---|
| B1 | ✅ | `prform."TranslationUsage"` (mês UTC `yyyy-MM`, caracteres, traduções; migração `AddTranslationUsage0120`). `TranslationUsageMeter` (singleton + hosted): total do mês em memória, relido do banco a cada 60 s; cada tradução soma sem a resposta esperar (upsert atômico `ON CONFLICT`), falha volta para a fila, grava o resto ao desligar; banco fora do ar não impede a tradução |
| B2 | ✅ | `TranslatorMonthlyCharLimit` no "Skills Configurations" (ausente = 500.000; 0 = desligado; "500.000" também vale), seção "Tradutor" no catálogo. `TranslationService` confere o limite antes de ir ao Google (só o que vai ao Google conta; repetida do cache passa mesmo no limite, menos com 0) → 429 com a mensagem. `GET api/v1/Translation/usage` (admin) |
| F1 | ✅ | Configurações → Tradutor: `app-translator-usage` acima do campo — barra, "X de Y caracteres (N%) · K traduções", aviso de limite acabado/desligado, custo máximo do mês acima da cota grátis; acompanha o valor digitado antes de salvar |
| Q1 | ✅ | prform 934 (+18 `Translation0120Tests`; catálogo 67 chaves do Skills) · front 17/17 (`translator-usage.spec.ts` +5) + `ng build` ok · `.t0120/` (banco `cime0120` do `cime0119`, API 5120, front 4220): `ui.mjs` 14/14 — soma exata com 20 traduções simultâneas, cache não conta, não-admin traduz mas não vê o gasto, ~60 ms por tradução, quadro + campo, custo antes de salvar, limite salvo bloqueia (429) e aparece no popover, 0 desliga, celular, gasto persiste após reiniciar |

## Log
- 2026-12-04: spec e plano (limite no PRMake, escolhido pelo usuário); B1, B2, F1, Q1.
