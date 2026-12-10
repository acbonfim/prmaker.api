# 0125 — Entrar com biometria (passkeys) e sessão encerrada por inatividade

Pedido do usuário (2026-12-10):

> Existe alguma maneira de integrar o nosso login aqui do PRMake a usar um login rápido usando o fingerprint do aparelho?
> Por ex., no meu MacBook usar a digital ou os métodos de login dele, quando tiver no iOS usar o Face ID, no Android usar os
> recursos de lá?
>
> Então abra uma feature pra isso. O ideal seria perguntar ao usuário após o primeiro login se ele deseja usar a impressão
> digital/Face ID (identificar automaticamente); ele marcou como sim, nas próximas só vai pedir ela.
>
> 2. Implementar um idle timeout configurável, começar com 10 minutos e deve ser possível configurar esse valor nas
>    configurações do PRMake.

## Parte 1 — Entrar com biometria (passkeys / WebAuthn)

Padrão **passkeys** (WebAuthn/FIDO2), no próprio navegador — sem app nativo. O sistema do aparelho confirma a pessoa com o
recurso que tiver: Touch ID ou senha do Mac, Face ID/Touch ID no iPhone/iPad, digital/rosto/PIN no Android, Windows Hello no
Windows. A biometria nunca sai do aparelho: ele guarda uma chave privada e a Cime.Auth guarda só a chave pública.

### Decisões

- **Oferta depois do login com senha**: entrou com senha num aparelho que tem biometria
  (`isUserVerifyingPlatformAuthenticatorAvailable`) e ainda sem passkey ativa nele → janela "Entrar mais rápido neste
  aparelho?" com o nome certo do recurso (Touch ID / Face ID / digital ou rosto / Windows Hello). Botões **Ativar**,
  **Agora não** (pergunta de novo no próximo login com senha) e **Não perguntar neste aparelho**. Configurações pode
  desligar a oferta.
- **Ativou = só a biometria nas próximas**: o aparelho guarda a marca local (usuário + id da credencial, nada secreto). Na
  tela de login, com a marca, a ação principal vira **"Entrar com Touch ID"** (rótulo do aparelho), disparada sozinha ao abrir
  onde o navegador deixa (o Safari exige um toque, então o botão grande fica à mão) e o link **"Usar senha"** como
  alternativa. A senha continua existindo (recuperação, aparelho novo, primeiro acesso).
- **Entrou com a passkey = mesmo login de hoje**: a Cime.Auth devolve o mesmo `UserDto` com access/refresh token; o front
  segue igual (api-key, realtime, uso/0079). A API de PR, a x-api-key e o realtime não mudam.
- **Mesmas regras do login com senha**: usuário desativado ou com e-mail não confirmado não entra; o login registra o evento
  de uso com o método (`password` | `passkey`).
- **Passkey sincronizada**: com iCloud Keychain / Google Password Manager a passkey criada num aparelho aparece nos outros da
  mesma conta — a marca local é criada no primeiro uso bem-sucedido naquele aparelho.
- **Meu perfil → "Entrar com biometria"**: lista das passkeys (nome do aparelho, criada em, último uso), renomear, remover e
  "Ativar neste aparelho". Removeu a do aparelho atual → some a marca local.
- **Gestão de usuários (admin)**: "Remover acessos por biometria" do usuário (aparelho perdido/roubado).
- **Credencial que o servidor não conhece mais** (removida em outro lugar) → a tela limpa a marca local e volta para a senha.
- **Domínio**: a passkey fica presa ao domínio do PRMake (RP ID por configuração `Passkeys:ServerDomain` + origens
  permitidas `Passkeys:AllowedOrigins`). Mudar o domínio do front invalida as passkeys (a pessoa ativa de novo).

## Parte 2 — Sessão encerrada por inatividade

### Decisões

- **Configurável em Configurações** (seção nova **Sessão e acesso**): `IdleTimeoutMinutes` (padrão **10**, de 1 a 480;
  0 = desligado), `IdleWarningSeconds` (padrão 60) e `PasskeyOfferEnabled` (padrão sim). Vale para todos; quem não é
  admin lê pelo `GET Session/settings`.
- **O que é atividade**: mouse, teclado, toque, rolagem e foco na aba — **da pessoa**. Atualizações automáticas (polling,
  tempo real, especialista trabalhando, tela ao vivo) não contam.
- **Várias abas = uma sessão**: atividade em qualquer aba mantém todas; o encerramento numa aba encerra as outras
  (`localStorage` + evento `storage`).
- **Aviso antes**: faltando `IdleWarningSeconds`, janela "Sua sessão vai encerrar em 0:59" com **Continuar conectado**.
- **Encerrou**: limpa tokens e api-key, desliga o tempo real, vai para o login com o motivo ("Sessão encerrada por
  inatividade") e, ao entrar de novo, volta para a mesma tela. Com passkey ativa, o retorno é só a biometria.
- **Aparelho dormindo / aba fechada**: ao acordar ou abrir o PRMake, se a última atividade passou do limite, encerra na hora
  (não depende do relógio da aba ter rodado).
- **Texto digitado não se perde à toa**: rascunhos que já são guardados (compositor do especialista etc.) continuam; o aviso
  dá tempo de continuar.

## Fora do escopo

- Imposição no servidor (o access token continua com 1 h e o refresh com 30 dias, sem registro de sessão); fica como passo
  seguinte se for preciso (refresh recusado por inatividade).
- SSO Microsoft (adiado, depende do admin do Entra).
- O "Salvar login" de hoje (guarda usuário e senha no `localStorage`) não muda nesta feature; com a biometria deixa de ser
  necessário — avaliar retirar depois.
