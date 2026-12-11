using solvace.executionplans.domain.Entities;

namespace solvace.executionplans.domain.Requests;

/// <summary>0080: mensagem de uma pessoa (o resto vem como multipart: arquivos e áudio).</summary>
public class PostCaseMessageRequest
{
    public string? Text { get; set; }
    /// <summary>Mensagem de voz: a transcrição revisada (o áudio vai nos arquivos).</summary>
    public string? Transcript { get; set; }
    public bool Voice { get; set; }
    public bool PeopleOnly { get; set; }
    public bool Deep { get; set; }
    public int? ReplyTo { get; set; }
    /// <summary>0129: pedido feito por um botão (cartão na mensagem + o pedido completo para a IA).</summary>
    public CaseIntent? Intent { get; set; }
}

public class EditCaseMessageRequest
{
    public string? Text { get; set; }
}

/// <summary>Resposta do especialista (MCP/REST com o token do caso).</summary>
public class CaseReplyRequest
{
    public string? Text { get; set; }
    public List<string>? Steps { get; set; }
    public int? ReplyTo { get; set; }
    /// <summary>Arquivos que ele subiu antes (números) e entram nesta mensagem.</summary>
    public List<int>? Files { get; set; }
    /// <summary>0107: escolha clicável (botões, escolha única, checklist ou lista suspensa).</summary>
    public CaseChoiceRequest? Choice { get; set; }
    /// <summary>0116: título da conversa a mais (o especialista resume o assunto na 1ª resposta).</summary>
    public string? Title { get; set; }
}

/// <summary>0107: o que o especialista oferece para a pessoa clicar.</summary>
public class CaseChoiceRequest
{
    /// <summary>buttons (padrão) | single | multi | select.</summary>
    public string? Mode { get; set; }
    public string? Question { get; set; }
    public List<CaseChoiceOption>? Options { get; set; }
    public bool AllowOther { get; set; }
    public string? OtherLabel { get; set; }
    /// <summary>Revisão de PR: botões fixos que agem no GitHub pela tela, com a integração pessoal de quem clica.</summary>
    public CaseChoicePr? Pr { get; set; }
}

/// <summary>0107: resposta da pessoa a uma escolha (ids das opções e/ou o texto da outra resposta).</summary>
public class CaseChoiceAnswerRequest
{
    public List<string>? Selected { get; set; }
    public string? Other { get; set; }
}

public class CasePointRequest
{
    public string? Text { get; set; }
    public string? Status { get; set; }
    public int? MessageNumber { get; set; }
}

public class CaseProposalRequest
{
    public string? Title { get; set; }
    public string? Summary { get; set; }
    public string? Phase { get; set; }
    public List<CaseProposalChange>? Changes { get; set; }
    /// <summary>Texto da mensagem que acompanha o cartão ("Chegamos a uma conclusão...").</summary>
    public string? Message { get; set; }
}

public class CaseProposalDecisionRequest
{
    public bool Accept { get; set; }
    /// <summary>Aceitar e já executar a nova versão.</summary>
    public bool Execute { get; set; }
    public string? Reason { get; set; }
}

public class CaseActionRequest
{
    public string? Title { get; set; }
    public string? Detail { get; set; }
    public string? Message { get; set; }
}

public class CaseActionDecisionRequest
{
    public bool Confirm { get; set; }
}

public class CaseActionFinishRequest
{
    public bool Ok { get; set; } = true;
    public string? Result { get; set; }
}

/// <summary>0116: título da conversa a mais (dado pela pessoa).</summary>
public class CaseThreadTitleRequest
{
    public string? Title { get; set; }
}
