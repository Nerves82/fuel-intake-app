using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace FuelIntake.Core.MicrosoftLists;

/// <summary>
/// A Microsoft List through Microsoft Graph, as the signed-in person. <paramref name="getToken"/> returns a Graph access
/// token for <see cref="VendorListSettings.Scopes"/> (the host does the Microsoft sign-in). Ported from NEKCA CRM's
/// call log List client.
/// </summary>
public sealed class GraphListClient(HttpClient http, VendorListSettings settings, Func<CancellationToken, Task<string>> getToken) : IListClient
{
    private const string Graph = "https://graph.microsoft.com/v1.0";
    private string? siteId, listId;
    /// <summary>The List's columns as last read, so writes can send multi-value columns the way SharePoint needs.</summary>
    private IReadOnlyList<ListColumn> knownColumns = [];

    // ---------- finding the site and the List ----------

    private async Task<string> SiteAsync(CancellationToken ct)
    {
        if (siteId is not null) return siteId;
        var (host, path) = settings.Site() ?? throw new ListException("The SharePoint site address in Settings isn't valid.");
        using var doc = await GetAsync(path.Length == 0 ? $"{Graph}/sites/{host}" : $"{Graph}/sites/{host}:{Uri.EscapeDataString(path).Replace("%2F", "/")}", ct,
            notFound: $"Couldn't find the SharePoint site {settings.SiteUrl}.");
        return siteId = doc.RootElement.GetProperty("id").GetString()!;
    }

    private async Task<string> ListAsync(CancellationToken ct)
    {
        if (listId is not null) return listId;
        var site = await SiteAsync(ct);
        var name = settings.ListName.Trim();
        string? url = $"{Graph}/sites/{site}/lists?$select=id,displayName,name&$top=200";
        while (url is not null)
        {
            using var doc = await GetAsync(url, ct);
            foreach (var l in doc.RootElement.GetProperty("value").EnumerateArray())
                if (string.Equals(l.Str("displayName"), name, StringComparison.OrdinalIgnoreCase) || string.Equals(l.Str("name"), name, StringComparison.OrdinalIgnoreCase))
                    return listId = l.Str("id")!;
            url = doc.RootElement.Str("@odata.nextLink");
        }
        throw new ListException($"Couldn't find a List called \"{settings.ListName}\" on that site, or you don't have access to it.");
    }

    private async Task<string> ItemsAsync(CancellationToken ct) => $"{Graph}/sites/{await SiteAsync(ct)}/lists/{await ListAsync(ct)}/items";

    // ---------- reading ----------

    public async Task<IReadOnlyList<ListColumn>> GetColumnsAsync(CancellationToken ct = default)
    {
        var site = await SiteAsync(ct);
        var list = await ListAsync(ct);
        using var doc = await GetAsync($"{Graph}/sites/{site}/lists/{list}/columns", ct);
        return knownColumns = ParseColumns(doc.RootElement);
    }

    public static IReadOnlyList<ListColumn> ParseColumns(JsonElement root)
    {
        var result = new List<ListColumn>();
        foreach (var c in root.GetProperty("value").EnumerateArray())
        {
            var type = ListColumnType.Other;
            IReadOnlyList<string> choices = [];
            var fillIn = false;
            var multi = false;
            if (c.TryGetProperty("text", out var text)) type = text.Bool("allowMultipleLines") ? ListColumnType.Note : ListColumnType.Text;
            else if (c.TryGetProperty("choice", out var choice))
            {
                type = ListColumnType.Choice;
                choices = choice.TryGetProperty("choices", out var ch) ? ch.EnumerateArray().Select(x => x.GetString() ?? "").ToList() : [];
                fillIn = choice.Bool("allowTextEntry");
                multi = choice.Str("displayAs") == "checkBoxes";
            }
            else if (c.TryGetProperty("number", out _) || c.TryGetProperty("currency", out _)) type = ListColumnType.Number;
            else if (c.TryGetProperty("boolean", out _)) type = ListColumnType.Boolean;
            else if (c.TryGetProperty("dateTime", out _)) type = ListColumnType.DateTime;
            else if (c.TryGetProperty("personOrGroup", out _)) type = ListColumnType.Person;
            result.Add(new ListColumn(c.Str("name") ?? "", c.Str("displayName") ?? "", type, choices, fillIn, c.Bool("readOnly"), multi, c.Bool("hidden")));
        }
        return result;
    }

    public async Task<IReadOnlyList<ListItem>> GetItemsAsync(CancellationToken ct = default)
    {
        var all = new List<ListItem>();
        string? url = $"{await ItemsAsync(ct)}?$expand=fields&$top=999";
        while (url is not null)
        {
            using var doc = await GetAsync(url, ct);
            all.AddRange(doc.RootElement.GetProperty("value").EnumerateArray().Select(ParseItem));
            url = doc.RootElement.Str("@odata.nextLink");
        }
        return all;
    }

    public static ListItem ParseItem(JsonElement e)
    {
        var fields = new Dictionary<string, object?>();
        if (e.TryGetProperty("fields", out var f))
            foreach (var p in f.EnumerateObject())
                fields[p.Name] = p.Value.ValueKind switch
                {
                    JsonValueKind.String => p.Value.GetString(),
                    JsonValueKind.Number => p.Value.GetDouble(),
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    // several choices ("Oil", "Propane")
                    JsonValueKind.Array => p.Value.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray(),
                    _ => null,
                };
        return new ListItem(int.Parse(e.Str("id") ?? "0"), fields);
    }

    public async Task<(string Name, string? Email)> GetMeAsync(CancellationToken ct = default)
    {
        using var doc = await GetAsync($"{Graph}/me?$select=displayName,mail,userPrincipalName", ct);
        var r = doc.RootElement;
        return (r.Str("displayName") ?? "", r.Str("mail") ?? r.Str("userPrincipalName"));
    }

    // ---------- writing ----------

    public async Task<int> CreateItemAsync(IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default)
    {
        using var response = await SendAsync(HttpMethod.Post, await ItemsAsync(ct), new { fields = Wire(fields, knownColumns) }, ct);
        await EnsureOk(response, ct);
        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        return int.Parse(doc.RootElement.Str("id") ?? "0");
    }

    public async Task UpdateItemAsync(int id, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default)
    {
        using var response = await SendAsync(HttpMethod.Patch, $"{await ItemsAsync(ct)}/{id}/fields", Wire(fields, knownColumns), ct);
        await EnsureOk(response, ct, notFound: "A row of the List was deleted by someone else meanwhile.");
    }

    public async Task DeleteItemAsync(int id, CancellationToken ct = default)
    {
        using var response = await SendAsync(HttpMethod.Delete, $"{await ItemsAsync(ct)}/{id}", null, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return; // already gone
        await EnsureOk(response, ct);
    }

    /// <summary>
    /// Field values as Microsoft Graph wants them: multi-value choice columns as a typed collection (SharePoint answers
    /// "500 generalException" to a single value there).
    /// </summary>
    public static Dictionary<string, object?> Wire(IReadOnlyDictionary<string, object?> fields, IReadOnlyList<ListColumn> columns)
    {
        var multi = columns.Where(c => c.Multi).Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        var wire = new Dictionary<string, object?>();
        foreach (var (key, value) in fields)
        {
            var v = value;
            if (multi.Contains(key))
            {
                wire[key + "@odata.type"] = "Collection(Edm.String)";
                v = v switch
                {
                    null => Array.Empty<string>(),
                    string[] many => many,
                    _ => new[] { Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "" },
                };
            }
            wire[key] = v;
        }
        return wire;
    }

    // ---------- HTTP ----------

    private async Task<JsonDocument> GetAsync(string url, CancellationToken ct, string? notFound = null)
    {
        using var response = await SendAsync(HttpMethod.Get, url, null, ct);
        await EnsureOk(response, ct, notFound);
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, object? body, CancellationToken ct)
    {
        string token;
        try { token = await getToken(ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { throw new ListException(VendorListSettings.SignInProblem(ex), ex); }

        for (var attempt = 1; ; attempt++)
        {
            using var request = new HttpRequestMessage(method, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (body is not null) request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            HttpResponseMessage response;
            try { response = await http.SendAsync(request, ct); }
            catch (HttpRequestException ex) { throw new ListException("Couldn't reach Microsoft 365. Check the internet connection.", ex); }
            if (attempt < 4 && response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
            {
                var wait = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(attempt * 2);
                response.Dispose();
                await Task.Delay(wait < TimeSpan.FromSeconds(30) ? wait : TimeSpan.FromSeconds(30), ct);
                continue;
            }
            return response;
        }
    }

    private async Task EnsureOk(HttpResponseMessage response, CancellationToken ct, string? notFound = null)
    {
        if (response.IsSuccessStatusCode) return;
        var code = "";
        var detail = "";
        try
        {
            using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            if (doc.RootElement.TryGetProperty("error", out var e))
            {
                code = e.Str("code") ?? "";
                detail = e.Str("message") ?? "";
                if (detail.Length > 300) detail = detail[..300] + "…";
            }
        }
        catch (JsonException) { }
        // Microsoft's own words help find which column it didn't like
        var said = detail.Length > 0 && !detail.Equals(code, StringComparison.OrdinalIgnoreCase) ? $" Microsoft said: \"{detail}\"" : "";
        throw new ListException(response.StatusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                "You don't have access to that List (or can't edit it), or the app hasn't been allowed to use that SharePoint site yet (ask IT to grant it).",
            HttpStatusCode.NotFound => notFound ?? $"Couldn't find the List \"{settings.ListName}\" or one of its rows.",
            HttpStatusCode.BadRequest when code.Length > 0 => $"The List refused the change ({code}). A value may not fit one of the List's columns.{said}",
            HttpStatusCode.InternalServerError when code.Contains("general", StringComparison.OrdinalIgnoreCase) =>
                $"The List couldn't save the change (Microsoft 365 answered {(int)response.StatusCode} {code}). One of the List's columns didn't accept what was sent.{said}",
            _ => $"Microsoft 365 answered {(int)response.StatusCode} {code}. Try again in a minute.{said}",
        });
    }
}

internal static class GraphJson
{
    public static string? Str(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public static bool Bool(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}
