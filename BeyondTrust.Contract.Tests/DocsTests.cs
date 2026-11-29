using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using static BeyondTrust.Contract.Tests.BtClient;

namespace BeyondTrust.Contract.Tests;

/// <summary>OpenAPI document and viewer.</summary>
[Collection(nameof(LiteApplication.Shared))]
public sealed partial class DocsTests(LiteApplication lite) : IAsyncLifetime
{
    private const string Document = "/_lite/openapi.json";
    private const string Viewer = "/_lite/docs";
    private const string Token = $"POST {Base}/auth/connect/token";

    private readonly BtClient _bt = lite.Shared.Connect();

    public async ValueTask InitializeAsync() => await _bt.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    // --- Document ---

    /// <summary>ENDPOINTS.md lists the API; the calls that only exist in the Lite are here.</summary>
    [Fact]
    public async Task Every_endpoint_is_in_the_document()
    {
        var contract = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "ENDPOINTS.md"), Ct);
        var api = ContractRow().Matches(contract).Select(row => $"{row.Groups["method"].Value} {Base}{row.Groups["path"].Value}").ToList();
        Assert.NotEmpty(api);
        string[] admin =
        [
            "GET /_lite/health", "GET /_lite/state", "POST /_lite/reset", "GET /_lite/faults", "POST /_lite/faults", "DELETE /_lite/faults",
        ];

        var documented = (await OperationsAsync()).Keys;
        Assert.Equal(api.Concat(admin).Select(WithoutNames).Order(), documented.Select(WithoutNames).Order());
    }

    [Fact]
    public async Task Every_endpoint_has_tag_summary_and_responses()
    {
        string[] tags = ["Auth", "Safes", "Folders and secrets", "Users", "Groups", "Lite admin"];
        foreach (var (name, operation) in await OperationsAsync())
        {
            Assert.Contains(Assert.Single(operation.GetProperty("tags").EnumerateArray()).GetString(), tags);
            Assert.True(operation.TryGetProperty("summary", out var summary) && summary.GetString() is not (null or ""), name);

            var responses = operation.GetProperty("responses").EnumerateObject().ToList();
            Assert.Contains(responses, r => r.Name is "200" or "201" or "204");
            Assert.All(responses.Where(r => r.Name[0] is '4' or '5'), r => Assert.Equal("string",
                r.Value.GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("type").GetString()));
        }
    }

    [Fact]
    public async Task Security_is_the_one_the_api_requires()
    {
        foreach (var (name, operation) in await OperationsAsync())
        {
            var secured = name.Contains(Base) && name != Token;
            Assert.Equal(secured, operation.TryGetProperty("security", out var security));
            if (!secured) continue;

            Assert.Equal(["provisioner", "operator", "readonly", "Bearer"],
                security.EnumerateArray().Select(s => Assert.Single(s.EnumerateObject()).Name));
            Assert.True(operation.GetProperty("responses").TryGetProperty("401", out _), name);

            var call = name.Replace("{userId}", "1").Replace("{groupId}", "1");
            var parts = PathParameter().Replace(call, Guid.Empty.ToString()).Split(' ');
            await StatusAsync(HttpStatusCode.Unauthorized, _bt.Http.SendAsync(new(new(parts[0]), parts[1]), Ct));
        }
    }

    [Fact]
    public async Task Injected_types_are_not_in_the_document()
    {
        var schemas = (await DocumentAsync()).GetProperty("components").GetProperty("schemas")
            .EnumerateObject().ToDictionary(s => s.Name, s => s.Value);
        Assert.DoesNotContain(schemas.Keys, s => s is "Caller" or "LiteStore" or "FaultRegistry" || s.StartsWith("Http"));
        var user = schemas["UserResponse"].GetProperty("properties");
        Assert.True(user.TryGetProperty("ClientSecret", out _));
        Assert.Equal("integer", user.GetProperty("UserID").GetProperty("type").GetString());

        foreach (var (name, operation) in await OperationsAsync())
        {
            string[] query = name == $"GET {Base}/secrets-safe/secrets" ? ["Path", "Title", "Separator", "Limit", "Offset", "Decrypt"] : [];
            var expected = PathParameter().Matches(name).Select(m => m.Groups[1].Value).Concat(query);
            Assert.Equal(expected, operation.TryGetProperty("parameters", out var parameters)
                ? parameters.EnumerateArray().Select(p => p.GetProperty("name").GetString()!)
                : []);
            if (name.StartsWith("GET ") || name.StartsWith("DELETE ")) Assert.False(operation.TryGetProperty("requestBody", out _), name);
        }
    }

    /// <summary>So that it works behind any port mapping.</summary>
    [Fact]
    public async Task Server_and_token_url_are_relative()
    {
        var document = await DocumentAsync();
        Assert.Equal("/", Assert.Single(document.GetProperty("servers").EnumerateArray()).GetProperty("url").GetString());
        var schemes = document.GetProperty("components").GetProperty("securitySchemes");
        foreach (var profile in (string[])["provisioner", "operator", "readonly"])
            Assert.Equal($"{Base}/auth/connect/token",
                schemes.GetProperty(profile).GetProperty("flows").GetProperty("clientCredentials").GetProperty("tokenUrl").GetString());
    }

    [Fact]
    public async Task Token_takes_a_form()
    {
        var form = Assert.Single((await OperationsAsync())[Token].GetProperty("requestBody").GetProperty("content").EnumerateObject());
        Assert.Equal("application/x-www-form-urlencoded", form.Name);
        var fields = form.Value.GetProperty("example").EnumerateObject().ToDictionary(f => f.Name, f => f.Value.GetString()!);
        Assert.Equal(["client_id", "client_secret", "grant_type"], fields.Keys.Order());
        await StatusAsync(HttpStatusCode.OK, _bt.Http.PostAsync($"{Base}/auth/connect/token", new FormUrlEncodedContent(fields), Ct));
    }

    /// <summary>Describing the form must not make routing answer 415.</summary>
    [Fact]
    public async Task Token_request_without_a_form_is_still_400() => await ErrorAsync(
        HttpStatusCode.BadRequest, _bt.Http.PostAsync($"{Base}/auth/connect/token", new StringContent("{}"), Ct));

    // --- Viewer ---

    [Fact]
    public async Task Browser_is_told_not_to_use_other_hosts()
    {
        var (policy, nonce) = await PolicyAsync();
        Assert.Equal("'none'", policy["default-src"]);
        Assert.Equal("'self'", policy["connect-src"]);
        Assert.Equal($"'self' 'nonce-{nonce}'", policy["script-src"]);
        Assert.Equal("'self' 'unsafe-inline'", policy["style-src"]);
        foreach (var directive in (string[])["base-uri", "form-action", "frame-ancestors"]) Assert.Equal("'none'", policy[directive]);
        string[] local = ["'none'", "'self'", "'unsafe-inline'", "data:", "blob:", $"'nonce-{nonce}'"];
        Assert.All(policy.Values.SelectMany(sources => sources.Split(' ')), source => Assert.Contains(source, local));

        Assert.NotEqual(nonce, (await PolicyAsync()).Nonce);
    }

    [Theory]
    [InlineData("\"proxyUrl\":\"\"")]
    [InlineData("\"telemetry\":false")]
    [InlineData("\"agent\":{\"disabled\":true}")]
    [InlineData("\"mcp\":{\"disabled\":true}")]
    [InlineData("\"showDeveloperTools\":\"never\"")]
    [InlineData("\"hideClientButton\":true")]
    [InlineData("\"persistSelectedClient\":false")]
    [InlineData("\"x-scalar-credentials-location\":\"body\"")]
    public async Task Viewer_is_configured_to_stay_local(string setting) =>
        Assert.Contains(setting, await _bt.Http.GetStringAsync(Viewer, Ct));

    [Fact]
    public async Task Viewer_only_loads_its_own_files()
    {
        using var response = await _bt.Http.GetAsync(Viewer, Ct);
        Assert.Equal("no-referrer", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
        var page = await response.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("://", page);
        Assert.DoesNotMatch("[\"'(=]//", page);
        Assert.Contains($"\"url\":\"{Document[1..]}\"", page);

        var scripts = LocalScript().Matches(page).Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.Contains("scalar.js", scripts);
        foreach (var name in scripts)
        {
            using var script = await _bt.Http.GetAsync(new Uri(response.RequestMessage!.RequestUri!, name), Ct);
            Assert.Equal(HttpStatusCode.OK, script.StatusCode);
            Assert.Contains("javascript", script.Content.Headers.ContentType?.MediaType);
        }
    }

    /// <summary>The page is served to anyone, so it must not show the credentials of another seed.</summary>
    [Fact]
    public async Task Custom_seed_is_not_shown()
    {
        var instance = lite.Rent();
        var bt = await instance.StartAsync(instance.WriteSeed(seed =>
        {
            seed["Users"]![0]!["ClientId"] = "custom-client";
            seed["Users"]![0]!["ClientSecret"] = "custom-secret";
        }));
        await StatusAsync(HttpStatusCode.OK, bt.RequestTokenAsync("custom-client", "custom-secret"));

        foreach (var path in (string[])[Viewer, Document])
        {
            var text = await bt.Http.GetStringAsync(path, Ct);
            Assert.DoesNotContain("custom-client", text);
            Assert.DoesNotContain("custom-secret", text);
        }
    }

    // --- Rest of the Lite ---

    [Theory]
    [InlineData("/_lite/docs-not-mapped")]
    [InlineData("/_lite/not-mapped")]
    [InlineData("/openapi/v1.json")]
    [InlineData("/scalar")]
    public async Task Other_paths_are_still_501(string path) =>
        await ErrorAsync(HttpStatusCode.NotImplemented, _bt.Http.GetAsync(path, Ct));

    [Theory]
    [InlineData(Viewer)]
    [InlineData(Document)]
    public async Task Faults_do_not_reach_the_documentation(string path)
    {
        await StatusAsync(HttpStatusCode.NoContent, _bt.Http.PostAsJsonAsync("/_lite/faults", new { Path = "*", Status = 503 }, Ct));
        await StatusAsync(HttpStatusCode.OK, _bt.Http.SendAsync(new(HttpMethod.Get, path) { Headers = { { "X-Lite-Fault", "503" } } }, Ct));
        await StatusAsync(HttpStatusCode.ServiceUnavailable, _bt.RequestTokenAsync("lite-readonly", "lite-secret-readonly"));
    }

    private async Task<JsonElement> DocumentAsync() => await JsonAsync(await _bt.Http.GetAsync(Document, Ct), HttpStatusCode.OK);

    private async Task<Dictionary<string, JsonElement>> OperationsAsync() =>
        (from path in (await DocumentAsync()).GetProperty("paths").EnumerateObject()
         from operation in path.Value.EnumerateObject()
         select (Name: $"{operation.Name.ToUpperInvariant()} {path.Name}", operation.Value)).ToDictionary(o => o.Name, o => o.Value);

    private async Task<(Dictionary<string, string> Policy, string Nonce)> PolicyAsync()
    {
        using var response = await _bt.Http.GetAsync(Viewer, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.TryGetValues("Content-Security-Policy", out var policies));
        var policy = Assert.Single(policies).Split(';', StringSplitOptions.TrimEntries).Select(d => d.Split(' ', 2)).ToDictionary(d => d[0], d => d[1]);

        var scripts = ScriptTag().Matches(await response.Content.ReadAsStringAsync(Ct));
        return (policy, Assert.Single(scripts.Select(s => WebUtility.HtmlDecode(Nonce().Match(s.Value).Groups[1].Value)).Distinct()));
    }

    /// <summary>ENDPOINTS.md shortens the names of some parameters.</summary>
    private static string WithoutNames(string operation) => PathParameter().Replace(operation, "{}");

    [GeneratedRegex(@"^\| `(?<method>[A-Z]+) (?<path>/[^`?]*)", RegexOptions.Multiline)]
    private static partial Regex ContractRow();

    [GeneratedRegex(@"\{(\w+)\}")]
    private static partial Regex PathParameter();

    [GeneratedRegex("<script[^>]*>")]
    private static partial Regex ScriptTag();

    [GeneratedRegex("nonce=\"([^\"]+)\"")]
    private static partial Regex Nonce();

    [GeneratedRegex("<script[^>]* src=\"([^\"]+)\"")]
    private static partial Regex LocalScript();
}
