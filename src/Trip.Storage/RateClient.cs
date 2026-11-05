using System.Globalization;
using System.Text.Json;

namespace Trip.Storage;

// Rates in the .trip convention: how many CNY one unit of the currency costs.
public sealed record RateQuote(Dictionary<string, decimal> Rates, string Source, string Date, string[] Missing);

// Two free, key-less daily sources: Frankfurter (European Central Bank reference rates, ~30
// currencies) first, then ExchangeRate-API's open endpoint (~160 currencies) for the rest.
public sealed class RateClient
{
    public const string FrankfurterUrl = "https://api.frankfurter.dev/v1/latest?base=CNY";
    public const string OpenUrl = "https://open.er-api.com/v6/latest/CNY";
    static readonly HttpClient Shared = new() { Timeout = TimeSpan.FromSeconds(10) };
    readonly Func<string, CancellationToken, Task<string>> get;
    public RateClient(Func<string, CancellationToken, Task<string>>? get = null) { this.get = get ?? ((url, token) => Shared.GetStringAsync(url, token)); }

    public async Task<RateQuote> Fetch(IEnumerable<string> currencies, CancellationToken token = default)
    {
        var wanted = currencies.Where(c => c != "CNY").Distinct().ToList();
        var rates = new Dictionary<string, decimal>(); var sources = new List<string>(); var dates = new List<string>(); Exception? failure = null;
        async Task Use(string url, string name, Func<string, (string Date, Dictionary<string, decimal> PerCny)> parse)
        {
            var missing = wanted.Where(c => !rates.ContainsKey(c)).ToList(); if (missing.Count == 0) return;
            try
            {
                var (date, perCny) = parse(await get(url, token)); int before = rates.Count;
                foreach (var code in missing) if (perCny.TryGetValue(code, out var value) && value > 0) rates[code] = Invert(value);
                if (rates.Count > before) { sources.Add(name); dates.Add(date); }
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or InvalidDataException or FormatException or KeyNotFoundException or InvalidOperationException) { if (token.IsCancellationRequested) throw; failure = e; }
        }
        await Use(FrankfurterUrl, "欧洲央行（Frankfurter）", ParseFrankfurter);
        await Use(OpenUrl, "ExchangeRate-API", ParseOpen);
        if (rates.Count == 0 && wanted.Count > 0) throw new InvalidDataException(failure == null ? "在线汇率中没有找到这些币种：" + string.Join("、", wanted) : "无法获取在线汇率，请检查网络连接后重试。", failure);
        return new(rates, string.Join(" / ", sources), dates.Count == 0 ? "" : dates.Min()!, wanted.Where(c => !rates.ContainsKey(c)).ToArray());
    }

    // 1 / (units per CNY), kept to 6 significant digits, as published rates are.
    public static decimal Invert(decimal unitsPerCny)
    {
        decimal value = 1m / unitsPerCny; if (value <= 0) throw new InvalidDataException("汇率无效。");
        int digits = Math.Clamp(5 - (int)Math.Floor(Math.Log10((double)value)), 0, 20);
        value = decimal.Round(value, digits, MidpointRounding.AwayFromZero);
        return value is > 0 and <= 1000000000 ? value : throw new InvalidDataException("汇率超出范围。");
    }

    public static (string Date, Dictionary<string, decimal> PerCny) ParseFrankfurter(string json)
    {
        using var doc = JsonDocument.Parse(json); var root = doc.RootElement;
        if (root.GetProperty("base").GetString() != "CNY") throw new InvalidDataException("汇率基准币种不正确。");
        var date = root.GetProperty("date").GetString() ?? ""; if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) throw new InvalidDataException("汇率日期无效。");
        return (date, Rates(root.GetProperty("rates")));
    }
    public static (string Date, Dictionary<string, decimal> PerCny) ParseOpen(string json)
    {
        using var doc = JsonDocument.Parse(json); var root = doc.RootElement;
        if (root.GetProperty("result").GetString() != "success" || root.GetProperty("base_code").GetString() != "CNY") throw new InvalidDataException("汇率服务返回错误。");
        var date = DateTimeOffset.FromUnixTimeSeconds(root.GetProperty("time_last_update_unix").GetInt64()).UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return (date, Rates(root.GetProperty("rates")));
    }
    static Dictionary<string, decimal> Rates(JsonElement rates) => rates.EnumerateObject().Where(r => r.Value.ValueKind == JsonValueKind.Number && r.Value.TryGetDecimal(out var v) && v > 0).ToDictionary(r => r.Name.ToUpperInvariant(), r => r.Value.GetDecimal());
}
