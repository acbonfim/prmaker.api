# 0124: e-mail do Outlook (Windows) — só leitura. -Cmd check | list (Arg1 = n, Arg2 = busca) | read (Arg1 = EntryID)
param([string]$Cmd = 'list', [string]$Arg1 = '', [string]$Arg2 = '')
try { $o = New-Object -ComObject Outlook.Application; $ns = $o.GetNamespace('MAPI') } catch { 'unavailable'; exit 0 }
if ($Cmd -eq 'check') { 'granted'; exit 0 }
$inbox = $ns.GetDefaultFolder(6).Items; $inbox.Sort('[ReceivedTime]', $true)
if ($Cmd -eq 'read') {
  $m = $ns.GetItemFromID($Arg1)
  [pscustomobject]@{ id = $Arg1; subject = $m.Subject; from = $m.SenderName; date = $m.ReceivedTime.ToString('s'); text = ($m.Body.Substring(0, [Math]::Min(6000, $m.Body.Length))) } | ConvertTo-Json -Compress
  exit 0
}
$n = if ($Arg1) { [int]$Arg1 } else { 20 }; $q = $Arg2.ToLower(); $list = @(); $i = 0
foreach ($m in $inbox) {
  if ($i -ge 500 -or $list.Count -ge $n) { break }; $i++
  if ($q -and -not ($m.Subject.ToLower().Contains($q) -or $m.SenderName.ToLower().Contains($q))) { continue }
  $list += [pscustomobject]@{ id = $m.EntryID; subject = $m.Subject; from = $m.SenderName; date = $m.ReceivedTime.ToString('s'); unread = $m.UnRead }
}
@($list) | ConvertTo-Json -Compress
