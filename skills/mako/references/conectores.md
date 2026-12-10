# Conectores do Mako nesta maquina

So use um conector **ligado** (`prmake_mako_connectors`). Leitura apenas. Depois de conferir, registre o estado com
`prmake_mako_permissions report device=<hostname> permissions='{"calendar":"granted"}'` (`denied` quando o sistema negar,
`unavailable` quando o app nao existir). Primeira leitura no macOS abre o pedido de permissao do sistema para o executor —
diga a pessoa para clicar em "Permitir" e tentar de novo.

## Calendário (macOS e Windows) — use SEMPRE o script
```bash
AG=~/.claude/skills/mako/scripts/agenda.sh
bash $AG check            # granted | prompt | denied | unavailable  → prmake_mako_permissions report (calendar)
bash $AG 1                # hoje
bash $AG 1 2026-12-11     # amanhã (AAAA-MM-DD)
bash $AG 7                # a semana a partir de hoje
```
- Saída boa: JSON `[{title, start, end, allDay, location, calendar, recurring, status}]` em horário local (`status: cancelled` =
  cancelado — diga, não trate como reunião).
- macOS: lê pelo **EventKit** (o motor do Calendário): só o intervalo pedido, todas as contas (iCloud, **Exchange/Outlook**,
  Google), recorrentes já expandidos, em segundos. `check` = `prompt` → a 1ª leitura mostra o aviso do macOS "Calendários" (até 90 s
  esperando): diga à pessoa para clicar em **Permitir**. Se negarem, cai na reserva pelo app Calendário (lenta), com tempo-limite.
- Saída de erro: `{"error": "permission-pending" | "permission-denied" | "slow", "message": "..."}` — repita a **message** para a
  pessoa, do jeito que veio. **`slow` NÃO é permissão** (agenda grande respondendo devagar): nunca diga "deve ser um aviso
  escondido" nesse caso. Nunca rode AppleScript solto no Calendário (sem tempo-limite ele trava minutos).
- Windows: Outlook com as recorrências.
- **Agenda ao vivo**: com o Calendário ligado, o executor da máquina confere a agenda a cada 5 min (sem você) e o PRMake avisa no
  feed: reunião nova, cancelada, saiu da agenda, mudou de horário, renomeada — e 1 h antes de cada reunião. "O que mudou na minha
  agenda?" = leia o feed (`prmake_mako_feed`), não releia a agenda inteira. Não crie tarefa recorrente só para vigiar a agenda.

## E-mail (macOS e Windows) — use SEMPRE o script
```bash
ML=~/.claude/skills/mako/scripts/mail.sh
bash $ML check              # granted | denied | unavailable (sem conta no app Mail) → prmake_mako_permissions report (outlook)
bash $ML list 20            # os 20 mais recentes da caixa de entrada (todas as contas)
bash $ML list 30 "release"  # filtrando assunto/remetente
bash $ML read <id>          # texto de um e-mail (cortado)
```
macOS: app **Mail** — a conta da empresa entra por Ajustes do Sistema → Contas de Internet → Microsoft Exchange (ou "Microsoft") com
**Mail** ligado (a mesma conta do Calendário). `unavailable` = sem conta no Mail: explique esse passo. O app Outlook para Mac
pode estar bloqueado pela licença ("A licença ... não habilita o acesso ao Outlook para Mac") e o **Outlook na Web não é
legível** pelo executor. Windows: Outlook instalado (COM).

## macOS (outros conectores)
```bash
hostname -s
# Contatos (por nome)
osascript -e 'tell application "Contacts" to get {name, value of emails} of (every person whose name contains "Maria")'
```

## Windows (PowerShell)
```powershell
$env:COMPUTERNAME
$o = New-Object -ComObject Outlook.Application; $ns = $o.GetNamespace("MAPI")
# Calendario: use o agenda.sh (chama o agenda.ps1 com as recorrencias)
# Caixa de entrada (20)
$ns.GetDefaultFolder(6).Items | Sort-Object ReceivedTime -Descending | Select -First 20 Subject, SenderName, ReceivedTime
# Contatos
$ns.GetDefaultFolder(10).Items | Where-Object { $_.FullName -like "*Maria*" } | Select FullName, Email1Address
```

## Navegador
Busca e leitura na web: WebSearch/WebFetch. Pagina que precisa de navegador (JS, login da pessoa): o Chrome sem janela da
skill validar-ambiente (`~/.claude/skills/validar-ambiente`), so leitura.
