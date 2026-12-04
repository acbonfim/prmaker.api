namespace solvace.prform.domain.Entities;

/// <summary>
/// 0120: gasto do tradutor da barra (0119) por mês — caracteres enviados ao Google e traduções. Uma linha por mês UTC
/// (<c>yyyy-MM</c>), somada com upsert atômico (várias instâncias da API). Tradução que sai do cache não conta.
/// </summary>
public class TranslationUsage
{
    public const int MonthLength = 7;

    public string Month { get; set; } = string.Empty;
    public long Characters { get; set; }
    public long Requests { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
