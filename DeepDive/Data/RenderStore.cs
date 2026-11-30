using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace DeepDive;

internal sealed class RenderStore : IStore, IDisposable
{
    private readonly HttpClient _client;

    private const string ServiceUrl = "https://deepdive-api-r9k9.onrender.com";

    public RenderStore()
    {
        if (!Uri.TryCreate(Environment.GetEnvironmentVariable("DEEPDIVE_API_URL") ?? ServiceUrl, UriKind.Absolute,
                out var address) || address.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("Set DEEPDIVE_API_URL to the HTTPS address of the Deep Dive API.");
        _client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            BaseAddress = address,
            Timeout = TimeSpan.FromSeconds(90)
        };
    }

    public string? ProfileName(Guid id) => Read<ProfileInfo>($"/profiles/{id}").Name;

    public void SignIn(Guid id, string name, string password, bool register)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, register ? "/profiles/register" : "/profiles/login")
        {
            Content = JsonContent.Create(new {id, name, password})
        };
        // Use the existing credential once to keep this user's saved workspaces.
        if (register && _client.BaseAddress!.GetLeftPart(UriPartial.Authority) == ServiceUrl &&
            Environment.GetEnvironmentVariable("DEEPDIVE_ACCESS_TOKEN")?.Trim() is {Length: > 0} legacy)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", legacy);
        using var response = SendRequest(request);
        var session = response.Content.ReadFromJsonAsync<ProfileSession>().GetAwaiter().GetResult();
        if (string.IsNullOrEmpty(session?.Token)) throw new InvalidOperationException("Sign-in failed.");
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.Token);
    }

    public IReadOnlyList<Space> GetSpaces() => Read<List<Space>>("/spaces");
    public IReadOnlyList<ItemType> GetTypes() => Read<List<ItemType>>("/types");

    public void SaveSpace(Space space)
    {
        using var response = Send(HttpMethod.Post, "/spaces", JsonContent.Create(space));
        space.Id = response.Content.ReadFromJsonAsync<SavedSpace>().GetAwaiter().GetResult()!.Id;
    }

    public void DeleteSpace(int id) { using var response = Send(HttpMethod.Delete, $"/spaces/{id}"); }
    public void SaveOrder(IReadOnlyList<int> ids) { using var response = Send(HttpMethod.Put, "/order", JsonContent.Create(ids)); }
    public void SaveResults(IReadOnlyList<Result> results) { using var response = Send(HttpMethod.Post, "/results", JsonContent.Create(results)); }

    private sealed record ProfileInfo(string? Name);
    private sealed record ProfileSession(string Token);
    private sealed record SavedSpace(int Id);

    private T Read<T>(string path)
    {
        using var response = Send(HttpMethod.Get, path);
        return response.Content.ReadFromJsonAsync<T>().GetAwaiter().GetResult()
            ?? throw new InvalidOperationException("The service returned an empty response.");
    }

    private HttpResponseMessage Send(HttpMethod method, string path, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };
        return SendRequest(request);
    }

    private HttpResponseMessage SendRequest(HttpRequestMessage request)
    {
        var response = _client.SendAsync(request).GetAwaiter().GetResult();
        if (response.IsSuccessStatusCode)
            return response;
        using (response)
        {
            string detail = response.ReasonPhrase ?? "Request failed";
            if (response.Content.Headers.ContentType?.MediaType == "application/json")
            {
                using var body = JsonDocument.Parse(response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
                if (body.RootElement.TryGetProperty("detail", out var value) && value.ValueKind == JsonValueKind.String)
                    detail = value.GetString() ?? detail;
            }
            throw new InvalidOperationException($"Render returned {(int)response.StatusCode}: {detail}");
        }
    }

    public void Dispose() => _client.Dispose();
}
