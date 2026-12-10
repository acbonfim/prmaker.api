# 0126 — Agenda ao vivo do Mako

Pedido (2026-12-10): "ele vai ver alterações de agenda, coisas novas e afins? Precisava que ele recebesse esses avisos em tempo
real, quando alguma alteração de agenda acontecer".

- Com o conector Calendário ligado, o executor da máquina da pessoa lê a agenda dos próximos 7 dias a cada 5 min (EventKit no macOS,
  Outlook no Windows), **sem o Claude e sem custo de IA**, e manda ao PRMake só quando mudou (ou a cada 30 min).
- O servidor compara com a foto anterior e publica no feed do Mako: reunião nova, cancelada, saiu da agenda, mudou de horário
  (inclusive ocorrência remarcada de recorrente), renomeada; e o aviso "Em N min" 1 h antes de cada reunião (daily ganha a ação
  "monte a minha fala"). A primeira foto é a base (sem avisos).
- Sem permissão na máquina: um aviso para liberar (não repete). O cartão do Calendário mostra "Agenda ao vivo: N compromissos ·
  máquina · conferida há X".
