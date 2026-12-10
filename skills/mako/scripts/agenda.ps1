# 0124: agenda do Outlook (Windows) entre Start e Start+Days, com as recorrências expandidas (IncludeRecurrences) — só leitura.
param([string]$Start = (Get-Date -Format 'yyyy-MM-dd'), [int]$Days = 1)
$from = [datetime]::ParseExact($Start, 'yyyy-MM-dd', $null); $to = $from.AddDays($Days)
$o = New-Object -ComObject Outlook.Application; $ns = $o.GetNamespace('MAPI')
$items = $ns.GetDefaultFolder(9).Items; $items.IncludeRecurrences = $true; $items.Sort('[Start]')
$f = "[Start] < '" + $to.ToString('g') + "' AND [End] > '" + $from.ToString('g') + "'"
$list = foreach ($i in $items.Restrict($f)) {
  [pscustomobject]@{ id = ($i.EntryID + '@' + $i.Start.ToString('s')); title = $i.Subject; start = $i.Start.ToString('s'); end = $i.End.ToString('s'); allDay = $i.AllDayEvent;
    location = $i.Location; calendar = 'Outlook'; recurring = $i.IsRecurring }
}
@($list) | ConvertTo-Json -Depth 3 -Compress
