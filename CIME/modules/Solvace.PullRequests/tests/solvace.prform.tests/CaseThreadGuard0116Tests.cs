using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using solvace.executionplans.application.Contracts;
using solvace.prform.Execution;
using Xunit;

namespace solvace.prform.tests;

/// <summary>
/// 0116: o token do especialista de uma conversa a mais tem o caso (escopos de hoje) e a conversa — ele só escreve na conversa
/// dele, nunca na principal nem em outra.
/// </summary>
public class CaseThreadGuard0116Tests
{
    private static readonly Guid Owner = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Asker = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid RequestId = Guid.Parse("44444444-4444-4444-4444-444444444444");

    [Fact]
    public void Token_claims_keep_the_case_and_add_the_conversation()
    {
        var user = Principal("E1092~2");
        Assert.Equal("E1092", CaseClaims.CardOf(user));
        Assert.Equal("E1092~2", CaseClaims.ChatOf(user));
        Assert.Equal("E1092", CaseClaims.ChatOf(Principal(null)));
    }

    [Theory]
    [InlineData("/api/v1/CaseChat/E1092~2/reply", true)]
    [InlineData("/api/v1/CaseChat/E1092%7E2/reply", true)]
    [InlineData("/api/v1/CaseChat/E1092/reply", false)]
    [InlineData("/api/v1/CaseChat/E1092~3/reply", false)]
    [InlineData("/api/v1/CaseChat/E1092/threads", false)]
    public async Task Specialist_writes_only_in_its_conversation(string path, bool allowed)
    {
        var called = false;
        var middleware = new CaseSpecialistMiddleware(_ => { called = true; return Task.CompletedTask; });
        var context = new DefaultHttpContext { User = Principal("E1092~2") };
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = path;
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes("{}"));
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context, CaseSpecialistGuardTests.QueueProxy.Create(new SpecialistRequester(Asker, "Ana Lima", Owner, "Dono")),
            new MemoryCache(new MemoryCacheOptions()));

        Assert.Equal(allowed, called);
        if (!allowed) Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
    }

    private static ClaimsPrincipal Principal(string? chat)
    {
        var claims = new List<Claim>
        {
            new("ExternalId", Owner.ToString()), new(ClaimTypes.Name, "Dono"), new(CaseClaims.Card, "E1092"), new(CaseClaims.Request, RequestId.ToString())
        };
        if (chat is not null) claims.Add(new Claim(CaseClaims.Chat, chat));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
    }
}
