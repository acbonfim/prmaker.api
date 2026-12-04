# 0119 — plano

| Fase | O quê | Depende |
|---|---|---|
| B1 | `Translation/` na API: `TranslationService` (Google v2 REST, `format=text`; credencial padrão do Google — no Cloud Run a conta de serviço; `Translation:ApiKey` opcional), destino automático (português; texto em português → inglês), cache em memória, teto de caracteres, erros claros (503 sem tradutor configurado). `POST api/v1/Translation` | — |
| B2 | Terraform: `translate.googleapis.com` nas APIs e `roles/cloudtranslate.user` para a conta de runtime | — |
| F1 | Botão ao lado do sino + popover (`cc-popover`): origem (detectar/escolher), ⇄, destino, texto, resultado com copiar; tradução enquanto digita (pausa curta, cancela a anterior, cache local); texto copiado sugerido ao abrir; uso conta como leitura | B1 (contrato) |
| Q1 | Testes de unidade (back e front) + e2e local com Google falso e a tela no Chrome headless | B1, F1 |
