using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace BimCatalog.Revit;

public sealed class ApiClient
{
    private readonly HttpClient client;
    private readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web);

    public ApiClient(string baseUrl, string? token = null)
    {
        client = new HttpClient { BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/") };
        if (!string.IsNullOrWhiteSpace(token))
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    public bool HasToken => client.DefaultRequestHeaders.Authorization is not null;

    public async Task<string> LoginAsync(string username, string password, CancellationToken cancellationToken = default)
    {
        var response = await client.PostAsJsonAsync("api/v1/auth/login", new { username, password }, json, cancellationToken);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<ApiTokenResponse>(json, cancellationToken);
        if (result is null || string.IsNullOrWhiteSpace(result.AccessToken)) throw new InvalidOperationException("Сервер не вернул токен доступа.");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", result.AccessToken);
        return result.AccessToken;
    }

    public async Task<IReadOnlyList<FamilyItem>> SearchAsync(string? query = null, string? discipline = null, int? year = null, CancellationToken cancellationToken = default)
    {
        var parameters = new List<string>();
        if (!string.IsNullOrWhiteSpace(query)) parameters.Add($"q={Uri.EscapeDataString(query)}");
        if (!string.IsNullOrWhiteSpace(discipline)) parameters.Add($"discipline={Uri.EscapeDataString(discipline)}");
        if (year is not null) parameters.Add($"year={year}");
        var path = "api/v1/families" + (parameters.Count == 0 ? "" : "?" + string.Join("&", parameters));
        var response = await client.GetFromJsonAsync<FamilyResponse>(path, json, cancellationToken);
        return response?.Families ?? [];
    }

    public async Task<byte[]> DownloadAsync(FamilyItem family, CancellationToken cancellationToken = default)
        => await client.GetByteArrayAsync(family.DownloadUrl, cancellationToken);

    public async Task<int> CreateRequestAsync(string type, string title, string description, int? familyId = null, CancellationToken cancellationToken = default)
    {
        var response = await client.PostAsJsonAsync("api/v1/requests", new { type, title, description, family_id = familyId }, json, cancellationToken);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<ApiRequestResponse>(json, cancellationToken);
        return result?.Id ?? throw new InvalidOperationException("Сервер не вернул номер заявки.");
    }
}

internal sealed record ApiTokenResponse(string AccessToken, string TokenType, int ExpiresIn, string Role);

internal sealed record ApiRequestResponse(int Id, string Status);
