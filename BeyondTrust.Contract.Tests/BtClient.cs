using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace BeyondTrust.Contract.Tests;

/// <summary>Thin client over a BeyondTrust target (Lite or real).</summary>
public sealed class BtClient(HttpClient http)
{
    public const string Base = "/BeyondTrust/api/public/v3";
    public const string SafesPath = "/secrets-safe/safes";
    public const string UsersPath = "/users";
    public const string GroupsPath = "/usergroups";

    public HttpClient Http { get; } = http;

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public Task<HttpResponseMessage> RequestTokenAsync(string clientId, string clientSecret) =>
        Http.PostAsync($"{Base}/auth/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = clientId,
            ["client_secret"] = clientSecret,
        }), Ct);

    public async Task<string> TokenAsync(string clientId, string clientSecret)
    {
        using var response = await RequestTokenAsync(clientId, clientSecret);
        var json = await JsonAsync(response, HttpStatusCode.OK);
        return json.GetProperty("access_token").GetString()!;
    }

    /// <summary>Goes back to the seed.</summary>
    public Task ResetAsync() => StatusAsync(HttpStatusCode.NoContent, Http.PostAsync("/_lite/reset", null, Ct));

    /// <summary>Token of one of the seed profiles.</summary>
    public Task<string> LoginAsync(string profile) => TokenAsync($"lite-{profile}", $"lite-secret-{profile}");

    public Task<HttpResponseMessage> Get(string token, string path) => SendAsync(HttpMethod.Get, path, token);

    public Task<HttpResponseMessage> Post(string token, string path, object? body = null) => SendAsync(HttpMethod.Post, path, token, body);

    public Task<HttpResponseMessage> Put(string token, string path, object body) => SendAsync(HttpMethod.Put, path, token, body);

    public Task<HttpResponseMessage> Delete(string token, string path) => SendAsync(HttpMethod.Delete, path, token);

    /// <summary>Not cancelled with the test.</summary>
    public Task<HttpResponseMessage> CleanUp(string token, string path) =>
        Http.SendAsync(Request(HttpMethod.Delete, path, token, body: null), CancellationToken.None);

    /// <param name="body">Sent as it is if it is an <see cref="HttpContent"/>; otherwise, as JSON.</param>
    public Task<HttpResponseMessage> SendAsync(
        HttpMethod method, string path, string? token = null, object? body = null, params (string Name, string Value)[] headers)
    {
        var request = Request(method, path, token, body);
        foreach (var (name, value) in headers) request.Headers.Add(name, value);
        return Http.SendAsync(request, Ct);
    }

    private static HttpRequestMessage Request(HttpMethod method, string path, string? token, object? body)
    {
        var request = new HttpRequestMessage(method, Base + path) { Headers = { Accept = { new("application/json") } } };
        if (token is not null) request.Headers.Authorization = new("Bearer", token);
        if (body is not null) request.Content = body as HttpContent ?? Json(body);
        return request;
    }

    public Task<HttpResponseMessage> CreateSafe(string token, string name) => Post(token, SafesPath, new { Name = name });

    public async Task<Guid> NewSafe(string token, string name) =>
        (await JsonAsync(await CreateSafe(token, name), HttpStatusCode.Created)).GetProperty("Id").GetGuid();

    public async Task<JsonElement> NewUser(string token, string name) => await JsonAsync(
        await Post(token, UsersPath, new { UserType = "Application", UserName = name, AccessPolicyID = 1 }),
        HttpStatusCode.Created);

    public async Task<int> NewGroup(string token, string name, bool isActive = true) => (await JsonAsync(
        await Post(token, GroupsPath, new { groupName = name, groupType = "BeyondInsight", isActive }),
        HttpStatusCode.Created)).GetProperty("GroupID").GetInt32();

    /// <summary>Creates an application user in the groups and returns its credential.</summary>
    public async Task<(int UserId, string ClientId, string ClientSecret)> NewMember(string token, string name, params int[] groupIds)
    {
        var user = await NewUser(token, name);
        var userId = user.GetProperty("UserID").GetInt32();
        foreach (var groupId in groupIds)
            await StatusAsync(HttpStatusCode.Created, Post(token, $"{UsersPath}/{userId}/usergroups/{groupId}"));
        return (userId, user.GetProperty("ClientID").GetString()!, user.GetProperty("ClientSecret").GetString()!);
    }

    public Task<HttpResponseMessage> SetGroupPermission(string token, int groupId, int permissionId, int levelId) =>
        Post(token, $"{GroupsPath}/{groupId}/permissions", new[] { new { PermissionID = permissionId, AccessLevelID = levelId } });

    public Task<HttpResponseMessage> Grant(string token, Guid safeId, int groupId, string flags, DateTimeOffset? expiresOn = null) =>
        Put(token, $"{SafesPath}/{safeId}/safe-permissions",
            new { PrincipalType = 1, PrincipalID = groupId, PermissionFlags = flags.Split(','), ExpiresOn = expiresOn });

    public async Task<JsonElement> Grants(string token, Guid safeId) =>
        await JsonAsync(await Get(token, $"{SafesPath}/{safeId}/safe-permissions"), HttpStatusCode.OK);

    private static JsonContent Json(object value) =>
        JsonContent.Create(value, value.GetType(), options: new JsonSerializerOptions { PropertyNamingPolicy = null });

    public static async Task<JsonElement> JsonAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"Expected {(int)expected}, got {(int)response.StatusCode}: {text}");
        return JsonSerializer.Deserialize<JsonElement>(text);
    }

    public static async Task StatusAsync(HttpStatusCode expected, Task<HttpResponseMessage> call)
    {
        using var response = await call;
        Assert.Equal(expected, response.StatusCode);
    }

    /// <summary>The call succeeds until the expiration, and is refused from then on.</summary>
    public static async Task RefusedOnceExpiredAsync(
        HttpStatusCode expected, DateTimeOffset expiresOn, Func<Task<HttpResponseMessage>> call)
    {
        var deadline = expiresOn.AddMinutes(1);
        while (true)
        {
            using var response = await call();
            var now = DateTimeOffset.UtcNow;
            if (response.StatusCode == expected)
            {
                Assert.True(now >= expiresOn, $"Refused at {now:O}, before {expiresOn:O}.");
                return;
            }

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(now < deadline, $"Still accepted at {now:O}, after {expiresOn:O}.");
            await Task.Delay(100, Ct);
        }
    }

    /// <summary>Errors are JSON strings.</summary>
    public static async Task<string> ErrorAsync(HttpStatusCode expected, Task<HttpResponseMessage> call)
    {
        using var response = await call;
        return (await JsonAsync(response, expected)).GetString()!;
    }
}
