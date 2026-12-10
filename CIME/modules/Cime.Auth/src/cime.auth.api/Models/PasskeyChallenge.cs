namespace cliqx.auth.api.Models;

/// <summary>
/// Desafio de uma cerimônia de passkey (0125) — o estado que o <c>IPasskeyHandler</c> devolve junto com as opções e
/// exige de volta na verificação. O fluxo pronto do <c>SignInManager</c> guarda isso num cookie, mas a auth usa JWT e o
/// front é de outra origem; aqui ele fica no banco, vale poucos minutos e é de uso único (apagado ao verificar).
/// </summary>
public class PasskeyChallenge
{
    public const string KindRegister = "register";
    public const string KindLogin = "login";
    public const int MaxKindLength = 16;

    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Kind { get; set; } = KindLogin;
    /// <summary>Quem está cadastrando (register). No login fica vazio: a passkey é que diz quem é.</summary>
    public int? UserId { get; set; }
    public string State { get; set; } = string.Empty;
    /// <summary>Horário "de parede" (DateTime.Now), como as demais datas da auth.</summary>
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
}
