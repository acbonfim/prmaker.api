using solvace.executionplans.domain.Entities;
using Xunit;

namespace solvace.executionplans.tests;

/// <summary>0129: Importar memória (comando para a outra IA, lista limpa, roteador) e o cartão do pedido.</summary>
public class MakoMemoryImport0129Tests
{
    private const string Snapshot = "## Identidade profissional\n- A pessoa se chama Alex.\n## Papel e responsabilidades\n- A pessoa cuida da sustentação.\n" +
                                    "## Ferramentas, stack e acessos\n- A pessoa usa .NET e Angular.\n" + "## Outros\n- " + "x ";

    [Fact]
    public void Reply_has_the_guidance_and_the_prompt_in_one_code_block()
    {
        var reply = MakoMemoryImport.Reply();
        Assert.StartsWith("Para eu aprender", reply);
        Assert.Contains("```text\n", reply);
        Assert.EndsWith("\n```", reply);
        Assert.Equal(2, reply.Split("```").Length - 1);
        Assert.Contains("## Dúvidas e dificuldades recorrentes", reply);
        Assert.Contains("NUNCA inclua senhas", reply);
    }

    [Fact]
    public void Snapshot_is_detected_and_routed_to_standard_not_heavy()
    {
        Assert.True(MakoMemoryImport.LooksLikeSnapshot(Snapshot));
        Assert.False(MakoMemoryImport.LooksLikeSnapshot("## só um título\ntexto"));
        var big = Snapshot + new string('a', 3000) + " análise relatório";
        Assert.Equal(MakoRouter.Standard, MakoRouter.Route(big, deep: false));
        Assert.Equal(MakoRouter.Heavy, MakoRouter.Route(new string('a', 3000), deep: false));
    }

    [Fact]
    public void Clean_drops_repeats_empties_and_existing_and_fixes_kinds()
    {
        var list = MakoMemoryImport.Clean(
        [
            ("- A pessoa prefere respostas curtas.", "preference", true),
            ("A pessoa prefere respostas curtas!", "preference", false),
            ("  ", "fact", false),
            ("A pessoa usa .NET.", "nada-disso", false),
            ("A pessoa trabalha na Solvace.", "fact", false)
        ], existing: ["a pessoa trabalha na solvace"]);
        Assert.Equal(2, list.Count);
        Assert.Equal(("A pessoa prefere respostas curtas.", "preference", true), list[0]);
        Assert.Equal(("A pessoa usa .NET.", "fact", false), list[1]);
    }

    [Fact]
    public void Clean_caps_the_import()
    {
        var many = Enumerable.Range(1, 200).Select(i => ((string?)$"Fato número {i} sobre a pessoa", (string?)"fact", false));
        Assert.Equal(MakoMemoryImport.MaxItems, MakoMemoryImport.Clean(many, []).Count);
    }

    [Fact]
    public void Intent_is_sanitized_and_reads_as_the_full_request_for_the_ai()
    {
        Assert.Null(CaseIntent.Create("x", "bolt", "  ", null, null));
        var i = CaseIntent.Create(" Memory-Import ", "<script>", "Importar", "sub", "Quero trazer a memória.")!;
        Assert.Equal("memory-import", i.Key);
        Assert.Equal("bolt", i.Icon);
        Assert.Equal("[pedido pelo botão \"Importar\"] Quero trazer a memória. — a pessoa disse: Vamos lá!", i.ContextText("Vamos lá!"));
        var back = CaseIntent.FromJson(i.ToJson())!;
        Assert.Equal("Importar", back.Title);
        Assert.Null(CaseIntent.FromJson("lixo"));
    }

    [Fact]
    public void Only_a_person_message_carries_an_intent()
    {
        var now = DateTimeOffset.UtcNow;
        var person = new CaseMessage("MAKO-1", 1, CaseAuthorKind.Person, Guid.NewGuid(), "Alex", CaseMessageKind.Text, "Vamos lá!", false, now);
        person.SetIntent(MakoMemoryImport.Intent());
        Assert.Equal(MakoMemoryImport.IntentKey, person.Intent!.Key);
        var mako = new CaseMessage("MAKO-1", 2, CaseAuthorKind.Specialist, null, "Mako", CaseMessageKind.Text, "oi", false, now);
        Assert.Throws<DomainException>(() => mako.SetIntent(MakoMemoryImport.Intent()));
    }
}
