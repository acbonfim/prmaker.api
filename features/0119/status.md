# 0119 — status

| Fase | Status | Notas |
|---|---|---|
| B1 | ✅ | `Translation/TranslationService.cs` (Google v2 REST, `format=text`, corpo com Content-Length; credencial padrão do Google — no Cloud Run a `cime-run-runtime`; `Translation:ApiKey`/`BaseUrl` opcionais), destino automático (português; texto em português → inglês; origem escolhida em português → inglês direto), mesmo idioma não chama o Google, cache em memória 1 h, teto 5000 caracteres, 400 (texto/idioma) e 503 (não liberado, 429, fora do ar) com mensagem para a tela. `POST api/v1/Translation` |
| B2 | ✅ | Terraform: `translate.googleapis.com` em `google_project_service.apis` e `google_project_iam_member.runtime_translate` (`roles/cloudtranslate.user`). **Falta aplicar** (`terraform apply` no diretório principal, state local) — até lá a tela mostra "ainda não está liberado no Google Cloud do PRMake" |
| F1 | ✅ | Botão `translate` antes do sino (dica "Traduzir texto") + `cc-popover` com `app-translator-panel`: origem (Detectar/Detectado: X/escolhida), ⇄, destino (Automático/escolhido, lembrado no localStorage), caixa com contador, resultado com copiar. Digitando: pausa de 350 ms e só a última vale (switchMap); colar/trocar idioma/Ctrl+Enter: na hora; repetida: cache da tela (50). Texto copiado: lido no clique (Chrome pede permissão uma vez), sugerido se ainda não foi sugerido (hash no localStorage), não é o que já está na caixa nem a tradução copiada, não é só link/número; Safari/Firefox: botão "Colar". Tradução conta como leitura nos dados de uso |
| Q1 | ✅ | prform 916 (+22 `Translation0119Tests`) · front 12/12 (`translator.spec.ts`) + `ng build` ok · `.t0119/` (banco `cime0119` do `cime0118`, API 5119, auth falso 55929, Google falso 55919, front 4219): `ui.mjs` 22/22 — API (detecção, pt→en, cache, idiomas, 400/503/401) e tela (botão antes do sino, dica, sugestão do copiado com prévia, foco, traduz o copiado, não repete a sugestão, ~390 ms da última tecla com 1 chamada, trocar destino lembrado, ⇄, copiar não vira sugestão, erro claro, celular dentro da tela) |

## Log
- 2026-12-03: spec e plano (Google Cloud Translation pela API, escolhido pelo usuário).
- 2026-12-04: B1, B2 (código), F1, Q1.
