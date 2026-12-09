using Newtonsoft.Json;
using System.Text;

namespace HR_web.API;

public class ApiService
{
    private readonly IHttpClientFactory _httpClientFactory;
    private const string ClientName = "SamhoAPI";

    public ApiService(IHttpClientFactory httpClientFactory)
    {
        _httpClientFactory = httpClientFactory;
    }


    public async Task<HttpResponseMessage?> GetAsync_Raw(string endpoint, string queryString = "")
    {
        var client = _httpClientFactory.CreateClient(ClientName);
        var url = endpoint;
        if (!string.IsNullOrEmpty(queryString))
            url += "?" + queryString;

        try { return await client.GetAsync(url); }
        catch { return null; }
    }

    // Có hạn chờ riêng (client chung timeout 300s) — dùng cho lệnh gọi nằm trên đường render mọi trang (vd theme mùa)
    public async Task<HttpResponseMessage?> GetAsync_Raw(string endpoint, string queryString, TimeSpan timeout)
    {
        var client = _httpClientFactory.CreateClient(ClientName);
        var url = string.IsNullOrEmpty(queryString) ? endpoint : endpoint + "?" + queryString;
        using var cts = new CancellationTokenSource(timeout);
        try { return await client.GetAsync(url, cts.Token); }
        catch { return null; }
    }

    public async Task<T?> GetAsync<T>(string endpoint, string queryString = "")
    {
        var client = _httpClientFactory.CreateClient(ClientName);
        var url = endpoint;
        if (!string.IsNullOrEmpty(queryString))
            url += "?" + queryString;

        try
        {
            var response = await client.GetAsync(url);
            if (response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync();
                if (!string.IsNullOrWhiteSpace(json) && !json.Trim().Equals("null", StringComparison.OrdinalIgnoreCase))
                    return JsonConvert.DeserializeObject<T>(json);
            }
            else
            {
                var errorText = await response.Content.ReadAsStringAsync();
                Console.WriteLine($"API Error: {response.StatusCode} - {errorText}");
            }
            return default;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Exception calling API: {ex.Message}");
            return default;
        }
    }

    public async Task<T?> GetAsync2<T>(string endpoint, string queryString = "")
    {
        var client = _httpClientFactory.CreateClient(ClientName);
        var url = endpoint;
        if (!string.IsNullOrEmpty(queryString))
            url += "?" + queryString;

        try
        {
            var response = await client.GetAsync(url);
            if (response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync();
                if (json.StartsWith("null", StringComparison.OrdinalIgnoreCase))
                    json = json[4..].Trim();

                if (!string.IsNullOrWhiteSpace(json) && !json.Trim().Equals("null", StringComparison.OrdinalIgnoreCase))
                    return JsonConvert.DeserializeObject<T>(json);
            }
            return default;
        }
        catch
        {
            return default;
        }
    }

    public async Task<T?> GetFullUrlAsync<T>(string fullUrl)
    {
        var client = _httpClientFactory.CreateClient(ClientName);
        try
        {
            var response = await client.GetAsync(fullUrl);
            if (response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync();
                if (!string.IsNullOrWhiteSpace(json))
                    return JsonConvert.DeserializeObject<T>(json);
            }
            return default;
        }
        catch
        {
            return default;
        }
    }


    public async Task<HttpResponseMessage?> GetRawAsync(string endpoint)
    {
        var client = _httpClientFactory.CreateClient(ClientName);
        try
        {
            return await client.GetAsync(endpoint);
        }
        catch
        {
            return null;
        }
    }


    public async Task<HttpResponseMessage?> PostFormAsync(string endpoint, Dictionary<string, string> formData)
    {
        var client = _httpClientFactory.CreateClient(ClientName);
        try
        {
            var content = new FormUrlEncodedContent(formData);
            return await client.PostAsync(endpoint, content);
        }
        catch
        {
            return null;
        }
    }


    // POST + đọc response dạng streaming (không buffer)
    public async Task<HttpResponseMessage?> PostStreamAsync(string endpoint, object data)
    {
        var client = _httpClientFactory.CreateClient(ClientName);
        try
        {
            var json = JsonConvert.SerializeObject(data);
            var req  = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
            return await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
        }
        catch { return null; }
    }

    public async Task<HttpResponseMessage?> PostAsync(string endpoint, object data)
    {
        var client = _httpClientFactory.CreateClient(ClientName);
        try
        {
            var json = JsonConvert.SerializeObject(data);
            var content = new StringContent(json, Encoding.UTF8, "application/json");
            return await client.PostAsync(endpoint, content);
        }
        catch
        {
            return null;
        }
    }


    public async Task<T?> PutAsync<T>(string endpoint, object data)
    {
        var client = _httpClientFactory.CreateClient(ClientName);
        try
        {
            var json = JsonConvert.SerializeObject(data);
            var content = new StringContent(json, Encoding.UTF8, "application/json");
            var response = await client.PutAsync(endpoint, content);
            if (response.IsSuccessStatusCode)
            {
                var result = await response.Content.ReadAsStringAsync();
                return JsonConvert.DeserializeObject<T>(result);
            }
            return default;
        }
        catch
        {
            return default;
        }
    }


    public async Task<T?> PatchAsync<T>(string endpoint, object data)
    {
        var client = _httpClientFactory.CreateClient(ClientName);
        try
        {
            var json = JsonConvert.SerializeObject(data);
            var request = new HttpRequestMessage(HttpMethod.Patch, endpoint)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
            var response = await client.SendAsync(request);
            if (response.IsSuccessStatusCode)
            {
                var result = await response.Content.ReadAsStringAsync();
                return JsonConvert.DeserializeObject<T>(result);
            }
            return default;
        }
        catch
        {
            return default;
        }
    }


    public async Task<bool> DeleteAsync(string endpoint, string queryString = "")
    {
        var client = _httpClientFactory.CreateClient(ClientName);
        var url = endpoint;
        if (!string.IsNullOrEmpty(queryString))
            url += "?" + queryString;
        try
        {
            var response = await client.DeleteAsync(url);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public async Task<HttpResponseMessage?> PutAsync_Raw(string endpoint, object data)
    {
        var client = _httpClientFactory.CreateClient(ClientName);
        try
        {
            var json    = JsonConvert.SerializeObject(data);
            var content = new StringContent(json, Encoding.UTF8, "application/json");
            return await client.PutAsync(endpoint, content);
        }
        catch { return null; }
    }

    public async Task<HttpResponseMessage?> DeleteAsync_Raw(string endpoint)
    {
        var client = _httpClientFactory.CreateClient(ClientName);
        try { return await client.DeleteAsync(endpoint); }
        catch { return null; }
    }
}
