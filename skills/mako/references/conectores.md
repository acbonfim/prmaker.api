# Conectores do Mako nesta maquina

So use um conector **ligado** (`prmake_mako_connectors`). Leitura apenas. Depois de conferir, registre o estado com
`prmake_mako_permissions report device=<hostname> permissions='{"calendar":"granted"}'` (`denied` quando o sistema negar,
`unavailable` quando o app nao existir). Primeira leitura no macOS abre o pedido de permissao do sistema para o executor —
diga a pessoa para clicar em "Permitir" e tentar de novo.

## macOS
```bash
hostname -s
# Calendario (hoje): titulo, inicio, fim
osascript -e 'set d to current date' -e 'set hours of d to 0' -e 'set minutes of d to 0' -e 'set e to d + 1 * days' \
  -e 'set out to ""' -e 'tell application "Calendar" to repeat with c in calendars' \
  -e 'repeat with ev in (every event of c whose start date >= d and start date < e)' \
  -e 'set out to out & (summary of ev) & " | " & ((start date of ev) as string) & " | " & ((end date of ev) as string) & linefeed' \
  -e 'end repeat' -e 'end repeat' -e 'return out'
# Contatos (por nome)
osascript -e 'tell application "Contacts" to get {name, value of emails} of (every person whose name contains "Maria")'
# Outlook (ultimos 20 da caixa de entrada: assunto, remetente, data)
osascript -e 'tell application "Microsoft Outlook" to get {subject, sender, time received} of (messages 1 thru 20 of inbox)'
```

## Windows (PowerShell)
```powershell
$env:COMPUTERNAME
$o = New-Object -ComObject Outlook.Application; $ns = $o.GetNamespace("MAPI")
# Calendario de hoje
$cal = $ns.GetDefaultFolder(9).Items; $cal.IncludeRecurrences = $true; $cal.Sort("[Start]")
$cal.Restrict("[Start] >= '" + (Get-Date).Date.ToString("g") + "' AND [Start] < '" + (Get-Date).Date.AddDays(1).ToString("g") + "'") | Select Subject, Start, End
# Caixa de entrada (20)
$ns.GetDefaultFolder(6).Items | Sort-Object ReceivedTime -Descending | Select -First 20 Subject, SenderName, ReceivedTime
# Contatos
$ns.GetDefaultFolder(10).Items | Where-Object { $_.FullName -like "*Maria*" } | Select FullName, Email1Address
```

## Navegador
Busca e leitura na web: WebSearch/WebFetch. Pagina que precisa de navegador (JS, login da pessoa): o Chrome sem janela da
skill validar-ambiente (`~/.claude/skills/validar-ambiente`), so leitura.
