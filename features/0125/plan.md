# 0125 — plano

| Fase | O quê | Depende |
|---|---|---|
| B1 | **Cime.Auth — passkeys.** Identity schema v3: `DefaultContext` passa a `IdentityDbContext<..., IdentityUserPasskey<int>>` + `options.Stores.SchemaVersion = IdentitySchemaVersions.Version3` (tabela `auth."AspNetUserPasskeys"`). Estado da cerimônia **no banco** (`auth."PasskeyChallenges"`: id, userId?, kind register/login, state, expiresAt 5 min, uso único) — a auth não usa cookie e o front é de outra origem, então o fluxo de `SignInManager` com cookie não serve; usar `IPasskeyHandler<User>` (`MakeCreationOptions`/`PerformAttestation`, `MakeRequestOptions`/`PerformAssertion`) com o estado explícito. Configuração `Passkeys:ServerDomain` + `Passkeys:AllowedOrigins` (dev: `localhost` / `http://localhost:4200`). `PasskeyService` + `PasskeysController` (contrato abaixo); login por passkey com as mesmas checagens do `LoginUser` (ativo, e-mail confirmado), mesmo `UserDto`/tokens, `DataUltimoLogin` e `LoginEvent` com `Method` (`password`/`passkey`, coluna nova). Nome/último uso da passkey nos metadados (`Name` do Identity + `LastUsedAt`). Remover do admin. Limpeza de desafios vencidos | — |
| B2 | **PRMake — configurações da sessão.** Plugin "Session Configurations" semeado por migração (idempotente) com `IdleTimeoutMinutes=10`, `IdleWarningSeconds=60`, `PasskeyOfferEnabled=true`; seção **sessao** ("Sessão e acesso") no `PluginSettingsCatalog` (tipos int/bool, limites 0–480 / 15–300). `GET api/v1/Session/settings` (qualquer logado, lê com cache curto, padrão se o plugin faltar) | — |
| F1 | **Front — biometria.** `PasskeyService` (suporte do aparelho, rótulo por plataforma, `parseCreationOptionsFromJSON`/`toJSON` com fallback base64url, marca local `prmake_passkey`). Login: com a marca → "Entrar com <recurso>" (auto onde o navegador deixa) + "Usar senha"; credencial desconhecida → limpa a marca. Pós-login extraído para um método único (senha e passkey). Janela de oferta depois do login com senha (Ativar / Agora não / Não perguntar neste aparelho; respeita `PasskeyOfferEnabled`). Meu perfil → "Entrar com biometria" (lista, renomear, remover, ativar neste aparelho). Gestão de usuários → "Remover acessos por biometria". Chamadas à auth com Bearer explícito (quirk do interceptor em `auth/*`) | B1 (contrato) |
| F2 | **Front — inatividade.** `IdleService`: escuta atividade da pessoa (mouse/teclado/toque/rolagem/foco, com throttle), última atividade compartilhada entre abas (`localStorage` + `storage`), aviso com contagem e "Continuar conectado", encerramento comum (tokens, api-key, realtime, `returnUrl`, motivo no login) propagado às outras abas; checagem ao abrir/acordar (`visibilitychange`); lê `Session/settings` depois do login e a cada 10 min; 0 = desligado. Configurações → seção "Sessão e acesso" (vem do catálogo) | B2 (contrato) |
| Q1 | Unidade: auth (desafio vencido/reusado, origem errada, usuário desativado, login por passkey grava evento), catálogo (chaves novas catalogadas), front (IdleService com relógio falso e duas "abas", rótulo por plataforma, oferta). e2e local (banco isolado, auth falso de e-mail): Chrome sem janela com **autenticador virtual** (CDP `WebAuthn.addVirtualAuthenticator`, `isUserVerified`) — login com senha → oferta → ativar → sair → entrar só com a biometria → remover no perfil → volta a senha; inatividade com limite de 1 min (aviso, continuar, encerrar, outra aba encerra junto, volta à mesma tela). Prints em `shots/`. Depois do deploy, prova em aparelho real (Mac Touch ID, iPhone Face ID, Android) — só funciona no domínio de produção | todas |

Ondas: B1 ∥ B2 → F1 ∥ F2 → Q1.

## Contrato da API

### Cime.Auth — base `api/v2/passkeys`

Respostas no `RetornoDto` de sempre (`{ message, success, statusCode, object }`); abaixo, o `object`.

- `POST passkeys/register/options` (Bearer) `{ }` → `{ challengeId, options }` (`PublicKeyCredentialCreationOptionsJSON`, `authenticatorSelection: { residentKey: "required", userVerification: "required", authenticatorAttachment: "platform" }`, `excludeCredentials` com as do usuário)
- `POST passkeys/register` (Bearer) `{ challengeId, credential, name }` → `Passkey` (400 `{ message }`: desafio vencido/usado, origem, verificação)
- `POST passkeys/login/options` (anônimo) `{ credentialId? }` → `{ challengeId, options }` (`PublicKeyCredentialRequestOptionsJSON`; `allowCredentials` = a da marca local, se vier; senão vazio = passkey descoberta)
- `POST passkeys/login` (anônimo) `{ challengeId, credential }` → mesmo `RetornoDto` do `v2/oauth/login` (`object` = `UserDto` com `accessToken`/`refreshToken`); 401 `{ message: "Passkey não reconhecida" }` (front limpa a marca), 403 desativado / e-mail não confirmado (mesmas mensagens do login)
- `GET passkeys` (Bearer) → `Passkey[]`
  - `Passkey { id (credentialId base64url), name, createdAt, lastUsedAt, transports[] }`
- `PUT passkeys/{id}` (Bearer) `{ name }` → `Passkey`
- `DELETE passkeys/{id}` (Bearer) → 204
- `DELETE passkeys/user/{externalId}` (admin) → `{ removed }`
- `POST user/GetAll` ganha `passkeys` (quantidade) por usuário

### PRMake — `api/v1/Session`

- `GET Session/settings` (autenticado) → `{ idleTimeoutMinutes, idleWarningSeconds, passkeyOfferEnabled }`

### Front — marcas locais

- `prmake_passkey` = `{ userName, credentialId, label }` (sem segredo)
- `prmake_passkey_declined` = `{ [userName]: true }` ("Não perguntar neste aparelho")
- `prmake_last_activity` = epoch ms; `prmake_session_end` = `{ at, reason }` (avisa as outras abas)

## Riscos / conferir na B1

- API exata do `IPasskeyHandler<TUser>` no .NET 10 (nomes conferidos no `Microsoft.AspNetCore.Identity.dll`: `MakePasskeyCreationOptionsAsync`, `MakePasskeyRequestOptionsAsync`, `PasskeyAttestationState`/`PasskeyAssertionState`); se o estado não puder ser serializado fora do cookie, cair para `Fido2NetLib`.
- RP ID de produção: o front e a auth em subdomínios do mesmo domínio → `ServerDomain` = domínio do front (conferir o host real do app antes do deploy; `App:WebBaseUrl`).
- Safari: `navigator.credentials.get` sem gesto pode ser recusado — o botão fica sempre visível.
