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

  Write-Host "PRMake: baixando o executor para esta maquina ($rid)..."
  try {
    $manifest = Invoke-RestMethod -UseBasicParsing -Uri "$origin/agent"
  } catch {
    throw "nao consegui falar com o PRMake em $origin (internet? VPN?)"
  }
  $expected = $null
  if ($manifest.sha256 -and $manifest.sha256.$rid) { $expected = ([string]$manifest.sha256.$rid).ToLowerInvariant() }

  $tmp = Join-Path ([IO.Path]::GetTempPath()) ("prmake-agent-" + [Guid]::NewGuid().ToString('N') + '.exe')
  Invoke-WebRequest -UseBasicParsing -Uri "$origin/agent/$rid" -OutFile $tmp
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

  & $bin pair --api $origin
  if ($LASTEXITCODE -ne 0) { throw 'a maquina nao foi conectada - rode o comando de novo' }

  Write-Host ''
  Write-Host 'Ligando o executor nesta maquina...'
  & $bin install
  if ($LASTEXITCODE -ne 0) { throw "nao consegui ligar o executor - veja $agentHome\agent.log" }

  Write-Host ''
  Write-Host 'Pronto! Continue na tela do PRMake (Primeiros passos): a preparacao desta maquina ja comecou.'
}
