using solvace.executionplans.domain.Entities;
using Xunit;

namespace solvace.executionplans.tests;

/// <summary>
/// 0116: várias conversas com o especialista na Mesa de gestão e no Especialista do PRMake — chave da conversa, título
/// automático/da pessoa/do especialista. A Bancada continua com uma conversa.
/// </summary>
public class CaseThreads0116Tests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-01T20:00:00Z");

    [Theory]
    [InlineData("E1092", "E1092", null)]
    [InlineData("E1092~2", "E1092", 2)]
    [InlineData("PRMAKE~3", "PRMAKE", 3)]
    [InlineData("E1092~1", "E1092", null)]
    [InlineData("78794", "78794", null)]
    public void Chat_key_splits_case_and_number(string key, string caseKey, int? number)
    {
        Assert.Equal(caseKey, ChatKey.CaseOf(key));
        Assert.Equal(number, ChatKey.NumberOf(key));
        Assert.Equal(number is not null, ChatKey.IsThread(key));
    }

    [Theory]
    [InlineData("E1092~2", "E1092~2")]
    [InlineData("e1092~2", "E1092~2")]
    [InlineData("prmake~4", "PRMAKE~4")]
    [InlineData("#E5", "E5")]
    public void Conversation_key_is_normalized(string raw, string expected) =>
        Assert.Equal(expected, CaseChat.NormalizeCard(raw));

    [Theory]
    [InlineData("78794~2")] // Bancada: uma conversa só
    [InlineData("E1092~x")]
    [InlineData("E1092~1")]
    public void Only_epic_and_prmake_have_extra_conversations(string raw) =>
        Assert.Throws<DomainException>(() => CaseChat.NormalizeCard(raw));

    [Fact]
    public void Thread_key_of_an_epic_is_not_a_devops_card()
    {
        Assert.False(OwnerKey.IsCard("E1092~2"));
        Assert.False(OwnerKey.IsCard("PRMAKE~2"));
        Assert.True(OwnerKey.IsCard("78794"));
    }

    [Fact]
    public void New_thread_starts_as_novo_chat_and_takes_the_first_message_as_title()
    {
        var t = new CaseThread("E1092", 2, Guid.NewGuid(), "Alex Carlos", Now);
        Assert.Equal("E1092~2", t.Key);
        Assert.Equal(CaseThread.DefaultTitle, t.Title);

        Assert.True(t.TitleFromMessage("quais eram os tipos de arquivos que eram aceitos fazer o upload no OPL legado? e no revamp?"));
        Assert.Equal("Quais eram os tipos de arquivos que eram aceitos fazer o…", t.Title);
        Assert.Equal(CaseThreadTitleSource.Message, t.TitleSource);
        Assert.False(t.TitleFromMessage("outra pergunta")); // só a primeira
    }

    [Fact]
    public void Specialist_refines_once_and_never_over_the_person()
    {
        var t = new CaseThread("PRMAKE", 3, null, "Ana", Now);
        t.TitleFromMessage("muda a skill de RCA");
        Assert.True(t.TitleFromSpecialist("Ajuste da skill de RCA"));
        Assert.Equal("Ajuste da skill de RCA", t.Title);
        Assert.False(t.TitleFromSpecialist("Outro título"));

        t.Rename("Meu título");
        Assert.Equal(CaseThreadTitleSource.Person, t.TitleSource);
        var p = new CaseThread("E9", 2, null, "Ana", Now);
        p.Rename("Da pessoa");
        Assert.False(p.TitleFromMessage("texto"));
        Assert.False(p.TitleFromSpecialist("do especialista"));
        Assert.Equal("Da pessoa", p.Title);
    }

    [Theory]
    [InlineData("Olha o print ![x](anexo:a.png) e `lup.asp:10`. Depois vemos", "Olha o print x e lup.asp:10")]
    [InlineData("**Relatório** de bugs do Kaizen\nsegunda linha", "Relatório de bugs do Kaizen")]
    [InlineData("```sql\nselect 1\n```\nvalida esse script", "Valida esse script")]
    [InlineData("https://x.y/z", "")]
    [InlineData("  ", "")]
    public void Summary_is_the_first_sentence_without_markup(string text, string expected) =>
        Assert.Equal(expected, CaseThread.Summarize(text));

    [Fact]
    public void Title_rules()
    {
        Assert.Throws<DomainException>(() => new CaseThread("78794", 2, null, "Ana", Now)); // Bancada
        Assert.Throws<DomainException>(() => new CaseThread("E1", 1, null, "Ana", Now));    // a principal não se cria
        var t = new CaseThread("E1", 2, null, "Ana", Now);
        Assert.Throws<DomainException>(() => t.Rename("  "));
        Assert.Throws<DomainException>(() => t.Rename(new string('x', CaseThread.MaxTitleLength + 1)));
    }

    [Fact]
    public void Snapshot_remembers_the_conversation()
    {
        var r = new ExecutionCodeRef(null, "E1092", "opl", "Alex", Now);
        r.MarkConversation("E1092~2");
        Assert.True(r.FromConversation);
        Assert.Equal("E1092~2", r.ConversationKey);
    }
}
