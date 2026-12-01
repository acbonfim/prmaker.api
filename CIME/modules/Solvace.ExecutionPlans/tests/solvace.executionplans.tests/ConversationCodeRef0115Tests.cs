using solvace.executionplans.application;
using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.Responses;
using Xunit;

namespace solvace.executionplans.tests;

/// <summary>
/// 0115 (E1092): o especialista citou código na conversa sem fotografia e a tela mostrava "Sem fotografia". Toda citação da
/// resposta precisa de fotografia; as da conversa são marcadas (o /clear apaga) e item/plano que as cita as promove.
/// </summary>
public class ConversationCodeRef0115Tests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-01T18:00:00Z");

    private static ExecutionCodeRefHeadResponse Head(string reference, string path, int start, int end, string? repo = "revamp_separado") =>
        new() { Ref = reference, Path = path, StartLine = start, EndLine = end, Repository = repo };

    private static readonly ExecutionCodeRefHeadResponse[] Heads =
    [
        Head("opl-office-accept", "projects/lib-shared-feature/src/lib/modals/svc-modal-lpp/components/lpp-tab/components/lpp-tab-office/lpp-tab-office.component.ts", 43, 52),
        Head("opl-step-accept", "projects/lib-shared-feature/src/lib/modals/svc-modal-lpp/components/lpp-tab/components/lpp-tab-step-by-step/lpp-tab-step-by-step.component.ts", 80, 80),
    ];

    [Fact]
    public void Citation_matching_a_snapshot_is_cited_and_the_one_without_is_missing()
    {
        var text = "Aceitos na aba Office (`lpp-tab-office.component.ts:43-52`); no legado, `lup_popup_incluir_anexo_upload.asp:13`.";

        var check = CodeCitations.Check(text, Heads);

        Assert.False(check.Ok);
        Assert.Equal(["opl-office-accept"], check.CitedRefs);
        Assert.Equal(["lup_popup_incluir_anexo_upload.asp:13"], check.Missing);
        Assert.Empty(check.UnknownRefs);
    }

    [Fact]
    public void Ref_links_are_cited_when_known_and_reported_when_unknown()
    {
        var text = "Ver [lpp-tab-step-by-step.component.ts:80](ref:opl-step-accept) e [x](ref:nao-existe).";

        var check = CodeCitations.Check(text, Heads);

        Assert.Equal(["opl-step-accept"], check.CitedRefs);
        Assert.Equal(["nao-existe"], check.UnknownRefs);
        Assert.Empty(check.Missing);
    }

    [Fact]
    public void Code_inside_fenced_blocks_and_urls_is_not_a_citation()
    {
        var text = "```ts\n// lpp-tab-office.component.ts:999\n```\nhttps://github.com/x/y/blob/master/a.ts:10";

        var check = CodeCitations.Check(text, []);

        Assert.True(check.Ok);
        Assert.Empty(check.CitedRefs);
    }

    [Fact]
    public void Reply_with_a_citation_without_snapshot_is_refused_with_how_to_fix()
    {
        var check = CodeCitations.Check("Fonte: `lup_registro_aba_documento.asp:78`.", Heads);

        var e = Assert.Throws<DomainException>(() => CaseChatApplication.UnphotographedError("E1092", check));

        Assert.Contains("lup_registro_aba_documento.asp:78", e.Message);
        Assert.Contains("prmake_github_code_ref", e.Message);
        Assert.Contains("prmake-plan.sh coderef E1092", e.Message);
        Assert.Contains("UC-", e.Message); // sem código: cite o item da Base
    }

    [Fact]
    public void Reply_with_every_citation_photographed_passes()
    {
        var check = CodeCitations.Check("[lpp-tab-office.component.ts:43-52](ref:opl-office-accept)", Heads);

        CaseChatApplication.UnphotographedError("E1092", check); // não lança
        Assert.True(check.Ok);
    }

    [Fact]
    public void Snapshot_from_the_conversation_is_marked_and_promotion_keeps_it_with_the_card()
    {
        var codeRef = new ExecutionCodeRef(null, "E1092", "opl-office-accept", "Alex Carlos", Now);
        Assert.False(codeRef.FromConversation);

        codeRef.MarkConversation();
        Assert.True(codeRef.FromConversation);

        Assert.True(codeRef.Promote());
        Assert.False(codeRef.FromConversation);
        Assert.False(codeRef.Promote()); // já é do card
    }

    [Fact]
    public void Recapture_keeps_the_origin()
    {
        var codeRef = new ExecutionCodeRef(null, "78794", "s1", "Alex Carlos", Now);
        codeRef.MarkConversation();

        codeRef.Capture(new ExecutionCodeCapture("edv-solvace", "a/b.asp", "abc", "master", "asp", 10, 12, 9, "a\nb\nc\nd", null, null, null, null, null), Now);

        Assert.True(codeRef.FromConversation);
    }
}
