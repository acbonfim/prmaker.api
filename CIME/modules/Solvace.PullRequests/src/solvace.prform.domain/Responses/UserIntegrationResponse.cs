namespace solvace.prform.domain.Responses;

/// <summary>Um plugin de uso pessoal e os campos que o usuário preenche ("Minhas integrações").</summary>
public class UserIntegrationResponse
{
    public int PluginId { get; set; }
    public string Description { get; set; } = string.Empty;

    /// <summary>Todos os campos do plugin preenchidos pelo usuário.</summary>
    public bool Configured { get; set; }

    /// <summary>Opcional: sem configuração, só o recurso dele fica indisponível (não bloqueia a tela).</summary>
    public bool Optional { get; set; }

    public List<UserIntegrationFieldResponse> Fields { get; set; } = new();
    public DateTimeOffset? UpdatedAt { get; set; }

    /// <summary>0108: como o segredo foi obtido (ex.: GitHub pelo OAuth, pelo gh desta máquina ou token colado); null = sem registro.</summary>
    public UserIntegrationConnectionResponse? Connection { get; set; }
}

/// <summary>0108: resumo não sensível da conexão de uma integração pessoal (nada de token aqui).</summary>
public class UserIntegrationConnectionResponse
{
    /// <summary><c>oauth</c> (GitHub pela web) | <c>gh</c> (GitHub desta máquina, pelo executor) | <c>token</c> (colado).</summary>
    public string Method { get; set; } = "token";

    /// <summary>Conta no serviço (ex.: login do GitHub).</summary>
    public string? Account { get; set; }

    /// <summary><c>ok</c> | <c>reconnect</c> (a renovação falhou de vez: conecte de novo).</summary>
    public string Status { get; set; } = "ok";

    /// <summary>Validade do token atual (OAuth com tokens que expiram); null = não expira.</summary>
    public DateTimeOffset? ExpiresAt { get; set; }

    /// <summary>O servidor renova sozinho (tem refresh token).</summary>
    public bool Renewable { get; set; }

    /// <summary>Acesso à organização configurada: <c>ok</c> | <c>restricted</c> (app não aprovado) | <c>sso</c> | <c>none</c> | <c>unknown</c>.</summary>
    public string? Access { get; set; }
    public string? AccessMessage { get; set; }
    public string? Organization { get; set; }
    public DateTimeOffset? CheckedAt { get; set; }
}

public class UserIntegrationFieldResponse
{
    public string Key { get; set; } = string.Empty;

    /// <summary>Nome amigável do campo (null = exibir a chave).</summary>
    public string? Label { get; set; }

    /// <summary>Campo do usuário que não é obrigatório (não conta para o plugin estar configurado).</summary>
    public bool Optional { get; set; }

    /// <summary>Sem valor do usuário, vale o valor global (em Value, com Suggested = true).</summary>
    public bool UsesGlobalDefault { get; set; }

    /// <summary>Campo fixo que não deve aparecer em "Minhas integrações".</summary>
    public bool Hidden { get; set; }

    /// <summary>Valor do usuário (ou sugestão do global, ver Suggested). Sempre null para campo sensível.</summary>
    public string? Value { get; set; }

    /// <summary>O usuário já salvou um valor não vazio para o campo.</summary>
    public bool HasValue { get; set; }

    /// <summary>Segredo: gravado criptografado e nunca devolvido.</summary>
    public bool Sensitive { get; set; }

    /// <summary>Value veio do plugin global como sugestão (o usuário ainda não salvou esse campo).</summary>
    public bool Suggested { get; set; }

    /// <summary>false = campo fixo, definido pelo administrador na configuração global (somente leitura).</summary>
    public bool Editable { get; set; } = true;

    /// <summary>Opções da lista de escolha (0032): valor global + sugestões do administrador. Vazio para sensível/fixo.</summary>
    public List<string> Suggestions { get; set; } = new();

    /// <summary>Texto de ajuda do campo definido pelo administrador (0032).</summary>
    public string? Help { get; set; }

    /// <summary>
    /// 0102: valores fechados da chave (catálogo 0086, tipo lista sem valor livre) — a tela mostra uma lista de escolha com os
    /// rótulos em vez do texto com sugestões. Vazio = campo livre.
    /// </summary>
    public List<UserIntegrationFieldOption> Options { get; set; } = new();
}

public class UserIntegrationFieldOption
{
    public string Value { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
}

public class UserIntegrationStatusResponse
{
    /// <summary>Nenhum plugin de uso pessoal obrigatório pendente (opcionais não contam).</summary>
    public bool Ready { get; set; }
    public List<UserIntegrationPendingResponse> Pending { get; set; } = new();
}

public class UserIntegrationPendingResponse
{
    public int PluginId { get; set; }
    public string Description { get; set; } = string.Empty;
}
