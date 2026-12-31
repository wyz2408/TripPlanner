using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Trip.Core;

namespace Trip.Storage;

public sealed class CloudError(int status, string code, string detail, int retry = 0) : Exception(detail)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
    public int Retry { get; } = retry;
}

public static class CloudData
{
    public static long L(this JsonNode n, string key) => n[key]?.GetValue<long>() ?? 0;
    public static bool Yes(this JsonNode n, string key) => n[key]?.GetValue<bool>() == true;
    public static string Key(string id) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id))).ToLowerInvariant();
    public static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    public static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TripPlanner", "TripCloud", Key(CloudApi.Host));
    public static JsonObject Read(string path) => !File.Exists(path) ? new() :
        JsonNode.Parse(ProtectedData.Unprotect(Convert.FromBase64String(File.ReadAllText(path)), null, DataProtectionScope.CurrentUser))!.AsObject();
    public static async Task Write(string path, JsonObject state)
    {
        var snapshot = state.Copy();
        await Task.Run(async () =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var data = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(snapshot), null, DataProtectionScope.CurrentUser);
            await WorkspaceStore.AtomicWrite(path, Convert.ToBase64String(data));
        });
    }
}

public sealed class CloudApi : IDisposable
{
    public const string Host = "https://23.95.226.13/v1/";
    static readonly JsonSerializerOptions Wire = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    readonly HttpClient http;
    readonly CancellationTokenSource stop = new();
    public CancellationToken Lifetime => stop.Token;
    public event Action? Expired;
    public CloudApi(string token = "", HttpMessageHandler? handler = null)
    {
        http = new(handler ?? new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = new(Host), Timeout = TimeSpan.FromSeconds(45), MaxResponseContentBufferSize = 32 * 1024 * 1024 };
        if (token != "") http.DefaultRequestHeaders.Authorization = new("Bearer", token);
    }
    public void Dispose() { stop.Cancel(); http.Dispose(); }
    public async Task<byte[]> Send(string path, string method = "GET", byte[]? bytes = null, string type = "application/json", long? revision = null, CancellationToken ct = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, Lifetime);
        var uri = new Uri(http.BaseAddress!, path);
        if (uri.Scheme != Uri.UriSchemeHttps || uri.Host != http.BaseAddress!.Host || uri.Port != http.BaseAddress.Port || !http.BaseAddress.IsBaseOf(uri)) throw new InvalidDataException("云服务地址无效");
        using var request = new HttpRequestMessage(new HttpMethod(method), uri);
        if (bytes != null)
        {
            request.Content = new ByteArrayContent(bytes);
            request.Content.Headers.ContentType = new(type);
            request.Content.Headers.ContentLength = bytes.Length;
        }
        using var response = await http.SendAsync(request, linked.Token).ConfigureAwait(false);
        var data = await response.Content.ReadAsByteArrayAsync(linked.Token).ConfigureAwait(false);
        linked.Token.ThrowIfCancellationRequested();
        if (!response.IsSuccessStatusCode)
        {
            int status = (int)response.StatusCode;
            JsonObject err = new();
            try { if (JsonNode.Parse(data) is JsonObject obj) err = obj; } catch (JsonException) { }
            var code = err.S("error");
            if (status == 401 && http.DefaultRequestHeaders.Authorization != null && code != "invalid_password") Expired?.Invoke();
            var message = code switch
            {
                "locked" => $"{err["holder"]?["nickname"]} 正在编辑，请稍后重试",
                "username_taken" => "该 TripID 已被使用",
                "username_cooldown" => "TripID 每 30 天可修改一次",
                "invalid_username" => "TripID 需为 3 至 24 位小写字母、数字或下划线",
                "invalid_email" => "请输入完整邮箱",
                "invalid_nickname" => "请检查昵称长度和字符",
                "login_failed" or "invalid_password" => "邮箱或密码错误",
                "password_policy" => "密码至少 6 个字符，不能全为空格",
                "registration_failed" or "registration_closed" => "无法注册，请检查邮箱或稍后重试",
                "request_pending" => "已存在好友申请，请刷新申请列表",
                "lookup_required" => "请重新查找该用户",
                "friendship_required" => "好友关系已失效",
                "recall_expired" => "超过两分钟，无法撤回",
                "quota_exceeded" => "行程云空间不足",
                "chat_quota_exceeded" => "聊天空间不足",
                "storage_low" => "服务器存储空间不足",
                "lock_expired" => "编辑授权已过期，请重新进入编辑",
                "shared_active" => "该行程已共享，请刷新共享列表",
                "membership_revoked" => "本轮共享已结束",
                "invalid_trip" => $"请检查行程内容和日期关联 {err.S("reason")}",
                _ => status switch { 401 => "请重新登录", 403 => "无访问权限", 404 => "未找到或已失效", 409 => "内容已变化，请刷新后核对", 429 => "请求频繁，请稍后重试", 413 => "内容超过大小限制", _ => $"请求失败（{status} {code}）" }
            };
            throw new CloudError(status, code, message, (int)(response.Headers.RetryAfter?.Delta?.TotalSeconds ?? 0));
        }
        if (revision != null && response.Headers.ETag?.Tag != $"\"{revision}\"") throw new CloudError(409, "revision_conflict", "云端内容已变化，请重新同步");
        return data;
    }
    public async Task<JsonObject> Call(string path, object? body = null, string? method = null, CancellationToken ct = default)
    {
        var bytes = await Send(path, method ?? (body == null ? "GET" : "POST"), body == null ? null : JsonSerializer.SerializeToUtf8Bytes(body, Wire), ct: ct).ConfigureAwait(false);
        if (bytes.Length == 0) return new();
        var n = JsonNode.Parse(bytes);
        return n as JsonObject ?? new JsonObject { ["items"] = n };
    }
}
