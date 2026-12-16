using System.Net;

namespace NuGetAgeGate.Tests;

public sealed class NuGetOrgClientTests
{
    const string Base = "https://api.nuget.org/v3/meta/";

    static string Leaf(string version, string published = "2026-12-01T10:00:00+00:00", string listed = "true") =>
        $$"""{ "catalogEntry": { "version": "{{version}}", "published": "{{published}}", "listed": {{listed}} } }""";

    static string Inline(params string[] leaves) =>
        $$"""{ "items": [ { "@id": "{{Base}}x#page", "items": [ {{string.Join(",", leaves)}} ] } ] }""";

    static (NuGetOrgClient Client, FakeServer Server) Create(string packageIndex)
    {
        var server = new FakeServer();
        server.Pages[NuGetOrgClient.ServiceIndex] =
            $$"""{ "resources": [ { "@id": "{{Base}}", "@type": "RegistrationsBaseUrl/3.6.0" } ] }""";
        server.Pages[$"{Base}some.package/index.json"] = packageIndex;
        return (new NuGetOrgClient(new HttpClient(server), _ => TimeSpan.Zero), server);
    }

    static Task<PublishInfo?> Find(NuGetOrgClient client, string version = "1.2.3") =>
        client.FindAsync("Some.Package", version, default);

    [Fact]
    public async Task Finds_the_publish_date_and_ignores_build_metadata()
    {
        var (client, _) = Create(Inline(Leaf("1.2.2"), Leaf("1.2.3+build.5", "2026-12-08T20:58:18Z")));

        Assert.Equal(new PublishInfo(new(2026, 12, 8, 20, 58, 18, TimeSpan.Zero)), await Find(client));
    }

    [Fact]
    public async Task Treats_the_year_1900_as_unlisted_and_not_as_old()
    {
        var (client, _) = Create(Inline(Leaf("1.2.3", "1900-01-01T00:00:00+00:00", "false")));

        Assert.Equal(new PublishInfo(null), await Find(client));
    }

    [Fact]
    public async Task Downloads_a_separate_page_once_for_two_versions()
    {
        var (client, server) = Create($$"""{ "items": [ { "@id": "{{Base}}page1.json" } ] }""");
        server.Pages[$"{Base}page1.json"] = $$"""{ "items": [ {{Leaf("1.2.3")}}, {{Leaf("1.2.4")}} ] }""";

        Assert.NotNull(await Find(client, "1.2.3"));
        Assert.NotNull(await Find(client, "1.2.4"));
        Assert.Equal(3, server.Requests.Count); // service index, package index, page
    }

    [Fact]
    public async Task Returns_null_for_an_unknown_package_or_version()
    {
        var (client, server) = Create(Inline(Leaf("1.2.3")));
        Assert.Null(await Find(client, "9.9.9"));

        Assert.Null(await client.FindAsync("Other", "1.0.0", default));
    }

    [Fact]
    public async Task Retries_a_server_error_and_then_succeeds()
    {
        var (client, server) = Create(Inline(Leaf("1.2.3")));
        server.Failures.Enqueue(HttpStatusCode.ServiceUnavailable);
        server.Failures.Enqueue(HttpStatusCode.TooManyRequests);

        Assert.NotNull(await Find(client));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway, 3)]
    [InlineData(HttpStatusCode.Forbidden, 1)]
    public async Task Throws_instead_of_guessing_when_nuget_org_does_not_answer(HttpStatusCode status, int expectedRequests)
    {
        var (client, server) = Create(Inline(Leaf("1.2.3")));
        for (var i = 0; i < 3; i++) server.Failures.Enqueue(status);

        await Assert.ThrowsAsync<GateException>(() => Find(client));
        Assert.Equal(expectedRequests, server.Requests.Count);
    }

    [Theory]
    [InlineData("https://evil.example/page.json")]
    [InlineData("http://api.nuget.org/page.json")]
    public async Task Does_not_follow_a_link_to_another_host_or_to_plain_http(string link)
    {
        var (client, server) = Create($$"""{ "items": [ { "@id": "{{link}}" } ] }""");

        await Assert.ThrowsAsync<GateException>(() => Find(client));
        Assert.DoesNotContain(link, server.Requests);
    }

    [Theory]
    [InlineData("""{ "unexpected": true }""")]
    [InlineData("""{ "items": [ { "@id": null } ] }""")]
    [InlineData("""{ "items": [ { "items": [ { "catalogEntry": { "version": null } } ] } ] }""")]
    public async Task Throws_when_the_metadata_has_an_unexpected_shape(string index)
    {
        var (client, _) = Create(index);

        await Assert.ThrowsAsync<GateException>(() => Find(client));
    }

    sealed class FakeServer : HttpMessageHandler
    {
        public Dictionary<string, string> Pages { get; } = [];
        public Queue<HttpStatusCode> Failures { get; } = [];
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            var url = request.RequestUri!.AbsoluteUri;
            Requests.Add(url);

            if (Failures.TryDequeue(out var failure)) return Task.FromResult(new HttpResponseMessage(failure));
            return Task.FromResult(Pages.TryGetValue(url, out var json)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
