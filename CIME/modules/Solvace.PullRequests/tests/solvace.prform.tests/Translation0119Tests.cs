using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using solvace.prform.domain.Entities;
using solvace.prform.Translation;
using Xunit;

namespace solvace.prform.tests;

/// <summary>0119: tradutor da barra do topo — idioma, destino automático, cache e erros do Google.</summary>
public class Translation0119Tests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData(" auto ", null)]
    [InlineData("PT", "pt")]
    [InlineData("zh-cn", "zh-CN")]
    [InlineData("pt-br", "pt-BR")]
    public void Language_codes_are_normalized(string? raw, string? expected) => Assert.Equal(expected, TranslationService.Lang(raw));

    [Theory]
    [InlineData("português")]
    [InlineData("en;drop")]
    [InlineData("e")]
    public void Invalid_language_is_refused(string raw) => Assert.Throws<DomainException>(() => TranslationService.Lang(raw));

    [Theory]
    [InlineData("pt", "pt-BR", true)]
    [InlineData("en", "EN", true)]
    [InlineData("zh-CN", "zh-TW", false)]
    [InlineData("pt", "en", false)]
    public void Same_language(string a, string b, bool same) => Assert.Equal(same, TranslationService.Same(a, b));

    [Fact]
    public async Task Detects_the_source_and_translates_to_portuguese()
    {
        var http = new FakeGoogle();
        var r = await Service(http).TranslateAsync(new TranslateRequest("Good morning"), default);
        Assert.Equal(new TranslateResponse("[pt] Good morning", "en", "pt", true), r);

        var sent = Assert.Single(http.Requests);
        Assert.Equal("text", sent["format"]!.GetValue<string>());
        Assert.Equal("pt", sent["target"]!.GetValue<string>());
        Assert.Null(sent["source"]);
        Assert.Contains("key=chave", http.Urls.Single());
    }

    [Fact]
    public async Task Text_already_in_portuguese_goes_to_english()
    {
        var http = new FakeGoogle();
        var r = await Service(http).TranslateAsync(new TranslateRequest("Bom dia, tudo bem?"), default);
        Assert.Equal(("pt", "en", true), (r.Source, r.Target, r.Detected));
        Assert.Equal("[en] Bom dia, tudo bem?", r.Text);
        Assert.Equal(["pt", "en"], http.Requests.Select(q => q["target"]!.GetValue<string>()));

        // Origem escolhida em português e destino automático: direto para o inglês.
        http.Requests.Clear();
        r = await Service(http).TranslateAsync(new TranslateRequest("Olá", "pt"), default);
        Assert.Equal(("pt", "en", false), (r.Source, r.Target, r.Detected));
        Assert.Equal("pt", Assert.Single(http.Requests)["source"]!.GetValue<string>());
    }

    [Fact]
    public async Task Chosen_languages_are_respected_and_same_language_does_not_call_google()
    {
        var http = new FakeGoogle();
        var r = await Service(http).TranslateAsync(new TranslateRequest("Hola", "es", "fr"), default);
        Assert.Equal(new TranslateResponse("[fr] Hola", "es", "fr", false), r);

        http.Requests.Clear();
        r = await Service(http).TranslateAsync(new TranslateRequest("Hello", "en", "EN"), default);
        Assert.Equal("Hello", r.Text);
        Assert.Empty(http.Requests);
    }

    [Fact]
    public async Task Repeated_translation_comes_from_the_cache()
    {
        var http = new FakeGoogle();
        var cache = new MemoryCache(new MemoryCacheOptions());
        await Service(http, cache).TranslateAsync(new TranslateRequest("Good morning", null, "es"), default);
        await Service(http, cache).TranslateAsync(new TranslateRequest("Good morning", "auto", "es"), default);
        Assert.Single(http.Requests);
    }

    [Fact]
    public async Task Limits_and_empty_text()
    {
        var s = Service(new FakeGoogle(), maxChars: 10);
        await Assert.ThrowsAsync<DomainException>(() => s.TranslateAsync(new TranslateRequest("   "), default));
        var e = await Assert.ThrowsAsync<DomainException>(() => s.TranslateAsync(new TranslateRequest(new string('a', 11)), default));
        Assert.Contains("10 caracteres", e.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, typeof(TranslationUnavailableException), "liberado")]
    [InlineData(HttpStatusCode.TooManyRequests, typeof(TranslationUnavailableException), "Muitas")]
    [InlineData(HttpStatusCode.InternalServerError, typeof(TranslationUnavailableException), "não respondeu")]
    [InlineData(HttpStatusCode.BadRequest, typeof(DomainException), "par de idiomas")]
    public async Task Google_errors_become_clear_messages(HttpStatusCode status, Type type, string text)
    {
        var e = await Assert.ThrowsAnyAsync<Exception>(() =>
            Service(new FakeGoogle(status)).TranslateAsync(new TranslateRequest("Hello", null, "pt"), default));
        Assert.IsType(type, e);
        Assert.Contains(text, e.Message);
    }

    internal static TranslationService Service(FakeGoogle http, IMemoryCache? cache = null, int maxChars = 5000,
        ITranslationSettings? settings = null, ITranslationUsageMeter? usage = null) =>
        new(new FakeFactory(http), cache ?? new MemoryCache(new MemoryCacheOptions()),
            Options.Create(new TranslationOptions { BaseUrl = "http://google.fake/v2", ApiKey = "chave", MaxChars = maxChars }),
            new GoogleTranslationCredential(NullLogger<GoogleTranslationCredential>.Instance),
            settings ?? new Translation0120Tests.FixedLimit(TranslationService.DefaultMonthlyCharLimit),
            usage ?? new Translation0120Tests.MemoryMeter(),
            NullLogger<TranslationService>.Instance);

    /// <summary>Google falso: detecta português por palavras comuns, senão inglês; traduz como "[destino] texto".</summary>
    internal sealed class FakeGoogle(HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public List<JsonNode> Requests { get; } = [];
        public List<string> Urls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Urls.Add(request.RequestUri!.ToString());
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!;
            Requests.Add(body);
            if (status != HttpStatusCode.OK)
                return new HttpResponseMessage(status) { Content = new StringContent("""{"error":{"message":"x"}}""") };
            var q = body["q"]!.GetValue<string>();
            var detected = q.Contains("Bom dia") || q.Contains("Olá") ? "pt" : "en";
            var translation = new JsonObject { ["translatedText"] = $"[{body["target"]}] {q}" };
            if (body["source"] is null) translation["detectedSourceLanguage"] = detected;
            var json = new JsonObject { ["data"] = new JsonObject { ["translations"] = new JsonArray(translation) } };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json") };
        }
    }

    private sealed class FakeFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
