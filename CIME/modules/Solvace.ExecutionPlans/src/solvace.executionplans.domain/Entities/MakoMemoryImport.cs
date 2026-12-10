namespace solvace.executionplans.domain.Entities;

/// <summary>
/// 0129: importar o que a outra IA da pessoa (ChatGPT, Gemini, Copilot, Claude…) já sabe sobre o trabalho dela. O botão "Importar
/// memória" põe na conversa o pedido (cartão) e a resposta do Mako com o comando para colar lá — sem IA. A pessoa cola a resposta
/// de volta; o Mako (skill, references/importar-memoria.md) resume, deixa tirar itens e grava tudo de uma vez
/// (<c>prmake_mako_memory import</c>, origem <see cref="MakoValues.MemorySource.Import"/>).
/// </summary>
public static class MakoMemoryImport
{
    public const string IntentKey = "memory-import";
    public const string Icon = "download";
    public const string Title = "Copie o que sua outra IA já sabe sobre você";
    public const string Subtitle = "Execute um comando lá, cole a resposta aqui e escolhemos juntos o que o Mako guarda.";
    public const string Said = "Vamos lá!";

    /// <summary>Quantas memórias uma importação grava no máximo.</summary>
    public const int MaxItems = 80;
    /// <summary>Por quanto tempo a importação fica "em andamento" (esperando a pessoa colar a resposta).</summary>
    public static readonly TimeSpan OpenFor = TimeSpan.FromDays(2);

    public static CaseIntent Intent() => CaseIntent.Create(IntentKey, Icon, Title, Subtitle,
        "Quero trazer para a sua memória o que a minha outra IA já sabe sobre o meu trabalho.")!;

    /// <summary>A resposta do Mako (sem IA): o que fazer e o comando, num bloco com o botão Copiar.</summary>
    public static string Reply() =>
        "Para eu aprender rápido o que a sua outra IA (ChatGPT, Gemini, Copilot, Claude…) já sabe sobre o seu trabalho:\n\n" +
        "1. Copie o comando abaixo (botão **Copiar**, no canto do bloco).\n" +
        "2. Cole na IA que você vinha usando — de preferência numa conversa nova, com a memória dela ligada.\n" +
        "3. Cole aqui a resposta inteira.\n\n" +
        "Depois eu mostro tudo o que entendi, você tira o que não quiser e só então eu guardo. Senha, token e dado de cliente nunca " +
        "entram na memória.\n\n" +
        "```text\n" + Prompt + "\n```";

    public const string Prompt =
        """
        Você está me ajudando a migrar o contexto profissional que você tem sobre mim para um novo assistente de trabalho: o Mako, do PRMake, a ferramenta que meu time usa para tratar cards do Azure DevOps, PRs no GitHub, a Base Solvace e a engenharia reversa dos nossos sistemas. Sua tarefa é montar, a partir das nossas conversas anteriores e da sua memória, um retrato fiel do que você sabe com segurança sobre o meu TRABALHO. A resposta vai direto para a memória do novo assistente: qualidade importa mais que quantidade.

        REGRAS DA RESPOSTA
        - Responda em português, num único bloco Markdown, com os títulos das seções abaixo. Pule a seção sobre a qual você não tem nada sólido; não invente nem deixe marcadores vazios.
        - Fale de mim na terceira pessoa ("a pessoa") em cada item.
        - Uma frase factual por item. Sem introdução, sem conclusão, sem narrativa.
        - Marque com "(inferido)" no fim o que você deduziu mas eu nunca disse com todas as letras.
        - Ignore comentários pontuais, a não ser que tenham sido claramente importantes.
        - NUNCA inclua senhas, tokens, chaves de API, connection strings, endereços com credencial, nem dados pessoais de clientes ou colegas (documentos, telefones, e-mails pessoais).
        - Deixe de fora assuntos pessoais sensíveis (saúde, finanças, família, religião, política), a menos que eu tenha pedido explicitamente para você lembrar.
        - Limite: 1.500 palavras.

        SEÇÕES

        ## Identidade profissional
        Como prefere ser chamada, cargo, empresa e time, cidade e fuso horário, idiomas que usa no trabalho.

        ## Papel e responsabilidades
        O que faz no dia a dia, pelo que responde, clientes, produtos ou módulos que atende, a quem se reporta.

        ## Sistemas, módulos e clientes que conhece
        Produtos, módulos, telas, integrações e clientes com que trabalha, e onde é referência ou ainda está aprendendo.

        ## Ferramentas, stack e acessos
        Linguagens, frameworks, bancos de dados, nuvem, IDEs, Azure DevOps, GitHub, AWS, VPN, SQL, ferramentas de IA, e a que ambientes ou sistemas tem acesso (só os nomes, nunca credenciais).

        ## Trabalho em andamento
        Projetos, cards, entregas e iniciativas ativas: objetivo, estado atual, próximos passos e restrições.

        ## Dúvidas e dificuldades recorrentes
        Os temas sobre os quais mais pergunta, onde costuma travar, o que precisa ser explicado de novo com frequência.

        ## Processos e rotinas
        Daily, sprint, deploy, QA, release, plantão, horários de trabalho, como o time organiza e prioriza o trabalho.

        ## Pessoas com quem trabalha
        Colegas, líderes e clientes recorrentes: primeiro nome, papel ou relação e o que for relevante para o trabalho.

        ## Preferências de comunicação
        Tom (informal ou formal, direto ou cuidadoso), tamanho das respostas, formato (tópicos, tabelas, código), idioma e o que pediu para evitar.

        ## Jeito de trabalhar e decisões
        Como decide, o que valoriza, o que frustra, padrões de qualidade e o que pediu explicitamente para fazer ou não fazer.

        ## Outros conhecimentos duráveis
        Qualquer coisa importante sobre o trabalho que não se encaixe acima e que não deve mudar no próximo ano.
        """;

    /// <summary>Texto colado que parece a resposta da outra IA (3+ títulos "## ").</summary>
    public static bool LooksLikeSnapshot(string? text) =>
        !string.IsNullOrEmpty(text) && text.Split('\n').Count(l => l.TrimStart().StartsWith("## ", StringComparison.Ordinal)) >= 3;

    /// <summary>Normaliza a lista que a IA mandou gravar: sem vazios, sem repetidos (entre si e com o que já existe), cortada.</summary>
    public static List<(string Text, string Kind, bool Pinned)> Clean(IEnumerable<(string? Text, string? Kind, bool Pinned)> items,
        IEnumerable<string> existing)
    {
        var seen = new HashSet<string>(existing.Select(Key), StringComparer.Ordinal);
        var result = new List<(string, string, bool)>();
        foreach (var (text, kind, pinned) in items)
        {
            var t = (text ?? string.Empty).Trim().TrimStart('-', '*', '•', ' ').Trim();
            if (t.Length < 3) continue;
            if (t.Length > MakoMemory.MaxTextLength) t = t[..MakoMemory.MaxTextLength];
            if (!seen.Add(Key(t))) continue;
            var k = MakoValues.MemoryKind.All.Contains((kind ?? string.Empty).Trim().ToLowerInvariant())
                ? kind!.Trim().ToLowerInvariant() : MakoValues.MemoryKind.Fact;
            result.Add((t, k, pinned));
            if (result.Count >= MaxItems) break;
        }
        return result;
    }

    private static string Key(string text) =>
        new string(text.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
}
