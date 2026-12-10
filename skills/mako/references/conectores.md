# Conectores do Mako nesta maquina

So use um conector **ligado** (`prmake_mako_connectors`). Leitura apenas. Depois de conferir, registre o estado com
`prmake_mako_permissions report device=<hostname> permissions='{"calendar":"granted"}'` (`denied` quando o sistema negar,
`unavailable` quando o app nao existir). Primeira leitura no macOS abre o pedido de permissao do sistema para o executor —
diga a pessoa para clicar em "Permitir" e tentar de novo.

## Calendário (macOS e Windows) — use SEMPRE o script
```bash
AG=~/.claude/skills/mako/scripts/agenda.sh
bash $AG check            # granted | denied | unavailable  → prmake_mako_permissions report (calendar)
bash $AG 1                # hoje
bash $AG 1 2026-12-11     # amanhã (AAAA-MM-DD)
bash $AG 7                # a semana a partir de hoje
```
Saída: JSON `[{title, start, end, allDay, location, calendar, recurring}]` em horário local. Lê todas as contas do Calendário
do macOS (iCloud, **Exchange/Outlook**, Google) e **expande os recorrentes** (daily, stand-ups, retros) — o AppleScript
simples (`every event whose start date…`) NÃO expande recorrência e devolvia o dia vazio. No Windows lê o Outlook com as
recorrências. Evento "Cancelado:" no título = cancelado (diga, não trate como reunião). `denied` → peça para liberar em
Ajustes do Sistema → Privacidade e Segurança → Automação (Calendário) e tentar de novo.

## macOS (outros conectores)
```bash
hostname -s
# Contatos (por nome)
osascript -e 'tell application "Contacts" to get {name, value of emails} of (every person whose name contains "Maria")'
# Outlook clássico (o "Novo Outlook" do Mac não tem AppleScript — aí o e-mail fica indisponível; diga isso, sem insistir)
osascript -e 'tell application "Microsoft Outlook" to get {subject, sender, time received} of (messages 1 thru 20 of inbox)'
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
