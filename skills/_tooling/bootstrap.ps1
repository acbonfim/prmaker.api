# Instalador de uma linha do PRMake para Windows (feature 0132) — o mesmo comando para todo mundo, sem chave nem código:
#   irm __PRMAKE_API_BASE__/install.ps1 | iex
# Baixa o executor (confere o sha256 publicado), conecta esta máquina à sua conta pela tela "Permitir" do PRMake (o código
# aparece aqui e o navegador abre sozinho) e liga o executor no logon. O resto (ferramentas, Claude Code, skills, PRMake no
# Claude) o executor prepara e mostra em PRMake -> Primeiros passos. PowerShell 5.1 ou mais novo.

& {
  $ErrorActionPreference = 'Stop'
  $ProgressPreference = 'SilentlyContinue'
  [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

  $base = if ($env:PRMAKE_API_BASE) { $env:PRMAKE_API_BASE } else { '__PRMAKE_API_BASE__' }
  $origin = $base.TrimEnd('/') -replace '/api/v[0-9.]+$', ''
  $rid = 'win-x64'

  $agentHome = if ($env:PRMAKE_AGENT_HOME) { $env:PRMAKE_AGENT_HOME } else { Join-Path $HOME '.prmake-agent' }
  $binDir = Join-Path $agentHome 'bin'
  $bin = Join-Path $binDir 'prmake-agent.exe'
  New-Item -ItemType Directory -Force -Path $binDir | Out-Null

  Write-Host "PRMake - instalacao nesta maquina ($rid)"
  Write-Host ''
  Write-Host '[1/3] Baixando o executor do PRMake (cerca de 15 MB - pode levar ate 1 minuto)...'

  try {
    $manifest = Invoke-RestMethod -UseBasicParsing -Uri "$origin/agent"
  } catch {
    throw "nao consegui falar com o PRMake em $origin (internet? VPN?)"
  }
  $expected = $null
  if ($manifest.sha256 -and $manifest.sha256.$rid) { $expected = ([string]$manifest.sha256.$rid).ToLowerInvariant() }

  $tmp = Join-Path ([IO.Path]::GetTempPath()) ("prmake-agent-" + [Guid]::NewGuid().ToString('N') + '.exe')
  # Progresso do Invoke-WebRequest deixa o download lento no PowerShell 5: mostra um aviso por tempo, sem a barra.
  $job = Start-Job -ScriptBlock { param($u, $o) $ProgressPreference = 'SilentlyContinue'; Invoke-WebRequest -UseBasicParsing -Uri $u -OutFile $o } -ArgumentList "$origin/agent/$rid", $tmp
  while ($job.State -eq 'Running') {
    Start-Sleep -Seconds 3
    $mb = if (Test-Path $tmp) { [math]::Round((Get-Item $tmp).Length / 1MB, 1) } else { 0 }
    Write-Host "      ... $mb MB"
  }
  Receive-Job $job -ErrorAction Stop | Out-Null
  Remove-Job $job
  Write-Host '      baixado.'

  if ($expected) {
    $actual = (Get-FileHash -Algorithm SHA256 -Path $tmp).Hash.ToLowerInvariant()
    if ($actual -ne $expected) {
      Remove-Item -Force $tmp
      throw 'o arquivo baixado nao confere com o publicado pelo PRMake (sha256) - tente de novo'
    }
  } else {
    Write-Host '   (o PRMake nao publicou o sha256 deste executor - seguindo sem conferir)'
  }
  # O executor em execucao (atualizacao) segura o arquivo: para antes de trocar.
  Get-Process -Name 'prmake-agent' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $bin } | Stop-Process -Force -ErrorAction SilentlyContinue
  Move-Item -Force -Path $tmp -Destination $bin
  Unblock-File -Path $bin -ErrorAction SilentlyContinue
  & $bin version | Out-Null
  if ($LASTEXITCODE -ne 0) { throw 'o executor baixado nao abriu nesta maquina' }

  Write-Host ''
  Write-Host '[2/3] Conectando esta maquina a sua conta do PRMake...'
  & $bin pair --api $origin
  if ($LASTEXITCODE -ne 0) { throw 'a maquina nao foi conectada - rode o comando de novo' }

  Write-Host ''
  Write-Host '[3/3] Ligando o executor nesta maquina...'
  & $bin install
  if ($LASTEXITCODE -ne 0) { throw "nao consegui ligar o executor - veja $agentHome\agent.log" }

  Write-Host ''
  Write-Host 'Pronto! Continue na tela do PRMake (Primeiros passos): a preparacao desta maquina ja comecou.'
}
