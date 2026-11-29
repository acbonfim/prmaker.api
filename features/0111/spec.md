# 0111 — Primeiros passos só com o necessário + IA da tela pelo executor

Pedido do usuário (2026-11-29): reduzir o que a pessoa precisa configurar antes de ver valor. Decisões da conversa:

- O mínimo para começar é o **PAT do Azure DevOps** e o **executor**; o resto é pedido **na hora em que a pessoa usa**.
- As chaves de IA (Claude/Gemini, API paga por uso) saem do onboarding: quem tem executor usa o Claude Code da própria
  assinatura para as ações de IA da tela (generalizando o que a 0102 fez com o Pergunte).
- Medição do funil foi descartada.
- Quem já tem tudo configurado não pode ser prejudicado.

## O que muda

### Primeiros passos
1. O guia de Primeiros passos mostra como **obrigatório** só o PAT do DevOps e o executor desta pessoa; GitHub (os três
   caminhos da 0108), Teams, IA e Meus acessos (0109) aparecem como "quando precisar", com o motivo.
2. **Na hora do uso**: quando uma ação precisa de uma integração que falta (GitHub ao abrir PR, Teams no "Pedir
   aprovação", IA numa ação de IA, acesso de banco/ambiente pedido por uma skill), a tela oferece "configurar agora"
   abrindo direto o passo a passo daquela integração, e volta à ação depois de salvar.
3. O guia não reabre para quem já está configurado; integrações já preenchidas aparecem como feitas.

### IA da tela pelo executor
4. Novo modo nas **AI Configurations** pessoais: as ações de IA da tela (descrição do PR, Root Cause, resumos,
   assistente e as demais que passam pelo provedor) rodam **pelo executor** da pessoa, com o Claude Code dela — sem chave
   de API. Mesmo desenho rápido da 0102 (Claude enxuto, modelo/esforço configuráveis no PRMake, pedido próprio na fila).
5. Padrão: quem **não tem chave** de provedor e tem executor → executor; quem já tem chave → continua no provedor
   (pode trocar). Executor desligado → mensagem clara ("ligue o executor ou configure uma chave"), sem cair em silêncio
   na chave de outra pessoa.
6. O pedido roda **sempre no executor de quem pediu** (regra de segurança do 78723), nunca em outra máquina.
7. Consumo continua aparecendo em Meu consumo de IA (origem executor).

## Fora desta feature
Ações de IA administrativas (guia/aprender/chat de seção da Base) continuam no provedor.
