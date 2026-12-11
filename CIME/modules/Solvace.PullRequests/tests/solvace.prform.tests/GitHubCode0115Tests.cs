using System.Reflection;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using ModelContextProtocol;
using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;
using solvace.github.domain.Responses;
using solvace.prform.Execution;
using Xunit;

namespace solvace.prform.tests;

/// <summary>
/// 0115: código pelo GitHub do PRMake (perfil de gestão sem clone) — a fotografia capturada pelo servidor segue a regra do
/// coderef.py, as ferramentas rodam com a integração de quem pediu e o especialista grava a fotografia do próprio caso pelo
/// script (antes o guarda negava o PUT).
/// </summary>
public class GitHubCode0115Tests
{
    private static readonly Guid Owner = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Asker = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid RequestId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private static GitHubFileResponse File(int lines, string path = "src/app/opl.component.ts") => new()
    {
        Repository = "revamp_separado", Path = path, Ref = "master", CommitSha = "abc123def4567",
        Text = string.Join('\n', Enumerable.Range(1, lines).Select(n => $"linha {n}")) + "\n"
    };

    [Fact]
    public void Capture_keeps_the_focus_with_context_and_the_commit()
    {
        var c = GitHubCodeMcpTools.Capture(File(200), 80, 85, 30, ExecutionCodeChange.Read, "Aceitos", null);

        Assert.Equal(80, c.StartLine);
        Assert.Equal(85, c.EndLine);
        Assert.Equal(50, c.FirstLine);
        Assert.StartsWith("linha 50\n", c.Snapshot);
        Assert.EndsWith("linha 115", c.Snapshot);
        Assert.Equal("abc123def4567", c.CommitSha);
        Assert.Equal("master", c.Branch);
        Assert.Equal("typescript", c.Language);
        Assert.Equal("revamp_separado", c.Repository);
    }

    [Fact]
    public void Capture_clips_the_context_at_the_file_edges()
    {
        var c = GitHubCodeMcpTools.Capture(File(10), 2, 3, 30, ExecutionCodeChange.Read, null, null);
        Assert.Equal(1, c.FirstLine);
        Assert.EndsWith("linha 10", c.Snapshot);
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(5, 4)]
    [InlineData(8, 12)]
    public void Capture_refuses_lines_out_of_the_file(int start, int end) =>
        Assert.Throws<McpException>(() => GitHubCodeMcpTools.Capture(File(10), start, end, 30, ExecutionCodeChange.Read, null, null));

    [Fact]
    public void Capture_shrinks_the_context_to_fit_600_lines()
    {
        var c = GitHubCodeMcpTools.Capture(File(2000), 1000, 1499, 300, ExecutionCodeChange.Read, null, null);
        var lines = c.Snapshot!.Split('\n').Length;
        Assert.True(lines <= ExecutionCodeRef.MaxSnapshotLines, $"{lines} linhas");
        Assert.True(c.FirstLine <= 1000);
    }

    [Theory]
    [InlineData("solvace-asp/lup/lup_popup_incluir_anexo_upload.asp", "asp")]
    [InlineData("Controllers/X.cs", "csharp")]
    [InlineData("a/b.component.html", "html")]
    [InlineData("README", null)]
    public void Language_comes_from_the_extension(string path, string? expected) =>
        Assert.Equal(expected, GitHubCodeMcpTools.LanguageOf(path));

    [Theory]
    [InlineData("prmake_github_search")]
    [InlineData("prmake_github_file")]
    [InlineData("prmake_github_code_ref")]
    public void GitHub_tools_run_with_the_integration_of_who_asked(string tool)
    {
        Assert.Contains(tool, CaseSpecialistMiddleware.ActingTools);
        Assert.True(CaseSpecialistMiddleware.IsAllowed(tool));
    }

    [Fact]
    public void GitHub_tools_exist()
    {
        var names = typeof(GitHubCodeMcpTools).GetMethods()
            .Select(m => m.GetCustomAttribute<ModelContextProtocol.Server.McpServerToolAttribute>()?.Name)
            .Where(n => n is not null).ToList();
        Assert.Equal(["prmake_github_search", "prmake_github_file", "prmake_github_code_ref", "prmake_pr_diff"], names);
    }

    [Theory]
    [InlineData("PUT", "/api/v1/ExecutionPlan/card/77434/code-refs/opl-accept", true)]
    [InlineData("PATCH", "/api/v1/ExecutionPlan/card/77434/code-refs/opl-accept", true)]
    [InlineData("PUT", "/api/v1/ExecutionPlan/card/99999/code-refs/opl-accept", false)]
    [InlineData("DELETE", "/api/v1/ExecutionPlan/card/77434/code-refs/opl-accept", false)]
    [InlineData("PUT", "/api/v1/ExecutionPlan/4f7a1a4e-0000-0000-0000-000000000000/code-refs/opl-accept", false)]
    public async Task Specialist_snapshots_code_only_in_its_own_case(string method, string path, bool allowed)
    {
        ClaimsPrincipal? seen = null;
        var called = false;
        var middleware = new CaseSpecialistMiddleware(c =>
        {
            called = true;
            seen = c.User;
            return Task.CompletedTask;
        });
        var context = new DefaultHttpContext { User = Principal() };
        context.Request.Method = method;
        context.Request.Path = path;
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes("{}"));
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context, CaseSpecialistGuardTests.QueueProxy.Create(new SpecialistRequester(Asker, "Ana Lima", Owner, "Dono")),
            new MemoryCache(new MemoryCacheOptions()));

        Assert.Equal(allowed, called);
        if (allowed)
            Assert.Equal(Asker.ToString(), seen!.FindFirst("ExternalId")!.Value); // como quem pediu
        else
            Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
    }

    private static ClaimsPrincipal Principal() => new(new ClaimsIdentity(
    [
        new Claim("ExternalId", Owner.ToString()),
        new Claim(ClaimTypes.Name, "Dono"),
        new Claim(CaseClaims.Card, "77434"),
        new Claim(CaseClaims.Request, RequestId.ToString())
    ], "test"));
}
