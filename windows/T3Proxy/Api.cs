using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace T3Proxy;

internal sealed class Api : IDisposable
{
    readonly HttpClient client;
    readonly CancellationToken stop;
    internal Api(Store store, CancellationToken stop = default)
    {
        this.stop = stop;
        client = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) {
            BaseAddress = new Uri(store.Endpoint + "/v8/management/"), Timeout = TimeSpan.FromSeconds(8) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", store.Connection.ManagementKey);
    }
    internal Task<JsonDocument> Get(string route) => Request(HttpMethod.Get, route, null);
    internal Task<JsonDocument> Post(string route, object body) => Request(HttpMethod.Post, route, body);
    internal Task<JsonDocument> Patch(string route, object body) => Request(HttpMethod.Patch, route, body);
    internal Task<JsonDocument> Delete(string route) => Request(HttpMethod.Delete, route, null);
    async Task<JsonDocument> Request(HttpMethod method, string route, object? body)
    {
        using var request = new HttpRequestMessage(method, route.TrimStart('/'));
        if (body != null) request.Content = JsonContent.Create(body);
        using var response = await client.SendAsync(request, stop);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"Proxy management returned {(int)response.StatusCode}.");
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }
    public void Dispose() => client.Dispose();
    internal static string Text(JsonElement value, string property) => value.ValueKind == JsonValueKind.Object &&
        value.TryGetProperty(property, out var field) ? field.ToString() : "";
    internal static bool Flag(JsonElement value, string property) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(property, out var field) && field.ValueKind == JsonValueKind.True;
}
