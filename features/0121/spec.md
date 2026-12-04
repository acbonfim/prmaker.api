# 0121 — VPN pela barra do PRMake

Pedido (2026-12-04): a Solvace usa o OpenVPN Connect. Conectar na VPN pelo PRMake, inclusive de outra máquina ou do
celular, usando o perfil que já existe no computador do executor, e mandar o código do autenticador (2FA) pela tela.

Regras do usuário:

1. Ícone ao lado do tradutor (barra do topo).
2. Círculo verde quando conectado e vermelho quando desconectado; cores e sombras no estilo dos botões "Sugestões" e
   "Situação atual".
3. Conectar remotamente (outra máquina ou celular) com o perfil que já está configurado na máquina do executor.
4. Informar remotamente o código do 2FA.
5. Reconhecer a VPN já conectada pelo cliente OpenVPN ou pela VPN nativa do sistema operacional.
6. Windows, macOS e Linux.

## Viabilidade (pesquisa de 2026-12-04)

- O OpenVPN Connect 3.x (Windows/macOS) não tem comando para conectar mandando senha + código: a linha de comando só
  importa/lista/remove perfis e muda ajustes (`--import-profile`, `--list-profiles`, `--set-setting`...). O atalho de
  conectar abre a janela e pede o código nela. No Linux não existe OpenVPN Connect (o cliente é o `openvpn3`).
- O perfil da Solvace (Access Server `securityaccess.solvacelabs.com`) usa `auth-user-pass` +
  `static-challenge "Enter Authenticator Code" 1` e certificado embutido — formato padrão do OpenVPN.
- Caminho viável nos 3 sistemas: o executor conecta com o **motor do OpenVPN 2.6** (o mesmo protocolo), usando o mesmo
  arquivo de perfil, pela interface de gerenciamento (`--management` em 127.0.0.1 com senha,
  `--management-query-passwords`, `--management-hold`), respondendo ao pedido de senha com
  `SCRV1:<senha base64>:<código base64>`.
- Abrir o túnel exige administrador: uma instalação única por máquina (`prmake-agent vpn setup`, com sudo/administrador)
  instala o serviço da VPN do PRMake, copia o perfil do OpenVPN Connect e guarda a senha da VPN só nesta máquina.
  Depois disso o executor (sem administrador) liga e desliga a VPN.

## Decisões

- A senha da VPN fica só na máquina (arquivo do executor com permissão 600), informada na instalação. Pela tela só passa
  o código de 6 dígitos (vale 30 s), nunca gravado no servidor.
- Só a máquina de quem pede (regra 78723): a tela conversa com o executor da própria pessoa.
- Estado da VPN (conectada/desconectada/conectando/pedindo código/erro, por onde) guardado no servidor por executor e
  avisado na hora pelo tempo real; o executor confere a cada 15 s e só avisa quando muda.
- Reconhece VPN já ligada por fora: macOS `scutil --nc list` (OpenVPN Connect 3.9 e VPNs do sistema) e o estado do
  OpenVPN Connect; Windows adaptadores OpenVPN/TAP/Wintun ativos e `Get-VpnConnection`; Linux `nmcli` (vpn/tun/wireguard)
  e `openvpn3 sessions-list`. Ligada por fora = verde, sem botão de desligar (desliga-se no próprio cliente).
