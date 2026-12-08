using System.Net.Http;
using System.Text.Json;
using EdgeKit.Core;

namespace EdgeKit.Module.Calculation.Services;

/// <summary>
/// On-demand, zero-background-polling currency exchange rate service.
/// Caches rates in EdgeKit's shared SQLite AppSettings and gracefully falls back offline.
/// </summary>
public sealed class CurrencyRateService
{
    private const string RatesKey = "Calc_CurrencyRatesJson";
    private const string UpdatedKey = "Calc_CurrencyRatesUpdatedUtc";
    private const string ApiUrl = "https://open.er-api.com/v6/latest/USD";

    // Lazy HttpClient: zero HTTP/TLS memory allocated until user explicitly opens Currency Converter
    private static readonly Lazy<HttpClient> LazyHttp = new(() =>
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30)
        };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(10),
            MaxResponseContentBufferSize = 128 * 1024 // 128 KB safety cap
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("EdgeKit/2.1");
        return client;
    }, isThreadSafe: true);

    private static HttpClient Http => LazyHttp.Value;

    // Reference fallback rates relative to 1 USD when completely offline
    private static readonly Dictionary<string, double> FallbackRates = new(StringComparer.OrdinalIgnoreCase)
    {
        ["USD"] = 1.0,
        ["TRY"] = 35.50,
        ["EUR"] = 0.92,
        ["GBP"] = 0.79,
        ["CHF"] = 0.88,
        ["JPY"] = 152.0,
        ["CAD"] = 1.40,
        ["AUD"] = 1.54,
        ["CNY"] = 7.25,
        ["SAR"] = 3.75,
        ["AED"] = 3.67,
        ["RUB"] = 96.0
    };

    private readonly IEdgeKitHost _host;
    private Dictionary<string, double> _rates;
    private DateTime? _lastUpdatedUtc;

    public bool IsLiveRatesLoaded => _lastUpdatedUtc.HasValue;
    public DateTime? LastUpdatedUtc => _lastUpdatedUtc;

    public CurrencyRateService(IEdgeKitHost host)
    {
        _host = host;
        _rates = new Dictionary<string, double>(FallbackRates, StringComparer.OrdinalIgnoreCase);
        LoadCachedRates();
    }

    private void LoadCachedRates()
    {
        try
        {
            var json = _host.GetSetting(RatesKey);
            if (!string.IsNullOrWhiteSpace(json))
            {
                var parsed = JsonSerializer.Deserialize<Dictionary<string, double>>(json);
                if (parsed != null && parsed.Count > 0)
                {
                    foreach (var kv in parsed)
                    {
                        if (kv.Value > 0) _rates[kv.Key] = kv.Value;
                    }
                }
            }

            var updatedStr = _host.GetSetting(UpdatedKey);
            if (DateTime.TryParse(updatedStr, null, System.Globalization.DateTimeStyles.RoundtripKind, out var dt))
            {
                _lastUpdatedUtc = dt;
            }
        }
        catch
        {
            // Keep fallback rates
        }
    }

    public async Task<bool> RefreshIfStaleAsync(bool force = false, CancellationToken ct = default)
    {
        if (!force && _lastUpdatedUtc.HasValue && (DateTime.UtcNow - _lastUpdatedUtc.Value) < TimeSpan.FromHours(6))
        {
            return true;
        }

        try
        {
            using var resp = await Http.GetAsync(ApiUrl, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

            if (!doc.RootElement.TryGetProperty("rates", out var ratesElem)) return false;

            var updated = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var code in FallbackRates.Keys)
            {
                if (ratesElem.TryGetProperty(code, out var val) && val.TryGetDouble(out var rate) && rate > 0)
                {
                    updated[code] = rate;
                }
            }

            if (updated.Count < 3) return false;

            _rates = updated;
            _lastUpdatedUtc = DateTime.UtcNow;

            _host.SetSetting(RatesKey, JsonSerializer.Serialize(_rates));
            _host.SetSetting(UpdatedKey, _lastUpdatedUtc.Value.ToString("O"));
            return true;
        }
        catch
        {
            return false;
        }
    }

    public double Convert(double amount, string fromCode, string toCode)
    {
        if (!_rates.TryGetValue(fromCode, out var fromRate) || fromRate <= 0) fromRate = 1.0;
        if (!_rates.TryGetValue(toCode, out var toRate) || toRate <= 0) toRate = 1.0;

        var inUsd = amount / fromRate;
        return inUsd * toRate;
    }
}
