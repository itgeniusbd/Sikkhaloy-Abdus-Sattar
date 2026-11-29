using System.Net.Http.Headers;
using System.Text.Json;

namespace Sikkhaloy.SyncApi.Services.Agent;

/// <summary>
/// Creates a ShurjoPay checkout order using credentials from configuration only
/// (ShurjoPay:BaseUrl / Username / Password / Prefix / ReturnUrl / CancelUrl). Used for AI credit packs.
/// The callback (ShurjoPayCallbackService) verifies with the same config credentials.
/// </summary>
public sealed class ShurjoPayOrderClient
{
    private const string DefaultBase = "https://engine.shurjopayment.com";
    private const string DefaultReturnUrl = "https://hybrid.sikkhaloy.com/payment/callback";
    private const string DefaultCancelUrl = "https://hybrid.sikkhaloy.com/payment/cancel";

    private readonly IHttpClientFactory _http;
    private readonly IConfiguration _config;

    public ShurjoPayOrderClient(IHttpClientFactory http, IConfiguration config)
    {
        _http = http;
        _config = config;
    }

    private string Cfg(string key, string fallback) =>
        string.IsNullOrWhiteSpace(_config[key]) ? fallback : _config[key]!.Trim();

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(_config["ShurjoPay:Username"]) && !string.IsNullOrWhiteSpace(_config["ShurjoPay:Password"]);

    public sealed record OrderCustomer(string Name, string Phone, string Email, string Address);

    public sealed record OrderResult(string? CheckoutUrl, string? SpOrderId, string? Error);

    public async Task<OrderResult> CreateOrderAsync(
        string orderId, int schoolId, decimal amount, decimal invoiceAmount, OrderCustomer customer, string note, CancellationToken ct)
    {
        if (!IsConfigured)
            return new OrderResult(null, null, "ShurjoPay is not configured (ShurjoPay:Username / ShurjoPay:Password).");

        var baseUrl = Cfg("ShurjoPay:BaseUrl", DefaultBase).TrimEnd('/');
        var http = _http.CreateClient();
        http.Timeout = TimeSpan.FromSeconds(45);

        using var tokenBody = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["username"] = _config["ShurjoPay:Username"]!,
            ["password"] = _config["ShurjoPay:Password"]!
        });
        using var tokenReq = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/api/get_token") { Content = tokenBody };
        tokenReq.Headers.TryAddWithoutValidation("User-Agent", "SikkhaloyHybrid/1.0");
        tokenReq.Headers.TryAddWithoutValidation("Accept", "application/json");
        using var tokenRes = await http.SendAsync(tokenReq, ct);
        var tokenJson = (await tokenRes.Content.ReadAsStringAsync(ct)).Trim();
        if (!tokenJson.StartsWith('{'))
            return new OrderResult(null, null, "ShurjoPay token error (HTTP " + (int)tokenRes.StatusCode + ").");
        using var tokenDoc = JsonDocument.Parse(tokenJson);
        var token = Text(tokenDoc.RootElement, "token");
        var storeId = Text(tokenDoc.RootElement, "store_id") ?? "";
        var execute = Text(tokenDoc.RootElement, "execute_url");
        if (string.IsNullOrWhiteSpace(token))
            return new OrderResult(null, null, "ShurjoPay token নেওয়া সম্ভব হয়নি।");

        var payUrl = string.IsNullOrWhiteSpace(execute) ? baseUrl + "/api/secret-pay" : execute!;
        using var payReq = new HttpRequestMessage(HttpMethod.Post, payUrl)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["token"] = token!,
                ["store_id"] = storeId,
                ["prefix"] = Cfg("ShurjoPay:Prefix", "SIK"),
                ["currency"] = "BDT",
                ["return_url"] = Cfg("ShurjoPay:ReturnUrl", DefaultReturnUrl),
                ["cancel_url"] = Cfg("ShurjoPay:CancelUrl", DefaultCancelUrl),
                ["amount"] = amount.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
                ["order_id"] = orderId,
                ["discount_amount"] = "0",
                ["disc_percent"] = "0",
                ["client_ip"] = "127.0.0.1",
                ["customer_name"] = customer.Name.Length > 50 ? customer.Name[..50] : customer.Name,
                ["customer_phone"] = customer.Phone,
                ["customer_email"] = customer.Email,
                ["customer_address"] = customer.Address,
                ["customer_city"] = "Dhaka",
                ["customer_state"] = "Dhaka",
                ["customer_postcode"] = "1200",
                ["customer_country"] = "Bangladesh",
                ["value1"] = schoolId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["value2"] = note.Length > 250 ? note[..250] : note,
                ["value3"] = invoiceAmount.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
                ["value4"] = ""
            })
        };
        payReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        payReq.Headers.TryAddWithoutValidation("User-Agent", "SikkhaloyHybrid/1.0");
        payReq.Headers.TryAddWithoutValidation("Accept", "application/json");
        using var payRes = await http.SendAsync(payReq, ct);
        var payJson = (await payRes.Content.ReadAsStringAsync(ct)).Trim();
        if (!payJson.StartsWith('{') && !payJson.StartsWith('['))
            return new OrderResult(null, null, "ShurjoPay gateway error (HTTP " + (int)payRes.StatusCode + ").");
        using var payDoc = JsonDocument.Parse(payJson);
        var pay = payDoc.RootElement.ValueKind == JsonValueKind.Array && payDoc.RootElement.GetArrayLength() > 0
            ? payDoc.RootElement[0]
            : payDoc.RootElement;
        var checkout = Text(pay, "checkout_url") ?? Text(pay, "payment_url");
        if (string.IsNullOrWhiteSpace(checkout))
            return new OrderResult(null, null, "ShurjoPay গেটওয়ে এরর: " + (Text(pay, "message") ?? Text(pay, "sp_massage") ?? "checkout_url পাওয়া যায়নি।"));
        var spOrderId = Text(pay, "sp_order_id") ?? Text(pay, "order_id") ?? Text(pay, "customer_order_id") ?? orderId;
        return new OrderResult(checkout, spOrderId, null);
    }

    private static string? Text(JsonElement el, string name)
    {
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(name, out var p))
            return null;
        return p.ValueKind switch
        {
            JsonValueKind.String => p.GetString(),
            JsonValueKind.Number => p.GetRawText(),
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            _ => p.GetRawText()
        };
    }
}