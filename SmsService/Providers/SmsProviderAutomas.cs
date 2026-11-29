using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace SmsService
{
    /// <summary>
    /// Automas (sms.automas.com.bd) HTTP API v3:
    /// GET {host}smsapiv3?apikey=&amp;sender=&amp;msisdn=&amp;smstext=[&amp;smsformat=8 for Unicode]
    /// Success = {"response":[{"status":0,"id":..,"msisdn":..}]}.
    /// Credentials come ONLY from the host app's appSettings (Web.config / App.config):
    ///   Automas_ApiKey, Automas_SenderId, optional Automas_BaseUrl.
    /// </summary>
    public class SmsProviderAutomas : ISmsProvider
    {
        private const string DefaultHostUrl = "https://api.automas.com.bd/";

        static SmsProviderAutomas()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        }

        private static string HostUrl
        {
            get
            {
                var host = (ConfigurationManager.AppSettings["Automas_BaseUrl"] ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(host)) host = DefaultHostUrl;
                return host.EndsWith("/") ? host : host + "/";
            }
        }

        private static string ApiKey => (ConfigurationManager.AppSettings["Automas_ApiKey"] ?? string.Empty).Trim();
        private static string SenderId => (ConfigurationManager.AppSettings["Automas_SenderId"] ?? string.Empty).Trim();

        private static void EnsureConfigured()
        {
            if (!IsRealValue(ApiKey) || !IsRealValue(SenderId))
                throw new Exception("Automas SMS is not configured. Add Automas_ApiKey and Automas_SenderId to appSettings in Web.config.");
        }

        private static bool IsRealValue(string value)
        {
            return !string.IsNullOrWhiteSpace(value)
                   && !value.StartsWith("YOUR_", StringComparison.OrdinalIgnoreCase)
                   && !value.StartsWith("REPLACE", StringComparison.OrdinalIgnoreCase)
                   && !value.StartsWith("<");
        }

        // Automas balance endpoint is not documented reliably. If the balance call fails,
        // do not block sending: Automas itself rejects the send with status 1000 when empty.
        private const int UnknownBalance = 1000000;

        public int GetSmsBalance()
        {
            EnsureConfigured();
            try
            {
                return GetSmsBalanceCore();
            }
            catch (Exception)
            {
                return UnknownBalance;
            }
        }

        private int GetSmsBalanceCore()
        {

            var custom = (ConfigurationManager.AppSettings["Automas_BalanceUrl"] ?? string.Empty).Trim();
            Uri address;
            if (!string.IsNullOrWhiteSpace(custom))
            {
                var url = custom.Replace("{apikey}", Uri.EscapeDataString(ApiKey));
                if (url.IndexOf("apikey=", StringComparison.OrdinalIgnoreCase) < 0)
                    url += (url.IndexOf('?') >= 0 ? "&" : "?") + "apikey=" + Uri.EscapeDataString(ApiKey);
                address = new Uri(url);
            }
            else
            {
                // Official docs: Balance Check API (Api-Key only). Response: {"response":"xxxx.xx"}.
                address = new Uri(HostUrl + "smsapiv3?apikey=" + Uri.EscapeDataString(ApiKey) + "&action=getbalance");
            }

            var request = (HttpWebRequest)WebRequest.Create(address);
            request.Method = "GET";
            request.Timeout = 30000;

            string body;
            try
            {
                using (var response = (HttpWebResponse)request.GetResponse())
                    body = ReadBody(response);
            }
            catch (WebException e)
            {
                if (e.Response == null) throw;
                using (var response = (HttpWebResponse)e.Response)
                    body = ReadBody(response);
            }

            return ParseBalance(body);
        }

        internal static int ParseBalance(string body)
        {
            if (string.IsNullOrWhiteSpace(body))
                throw new Exception("Empty response from Automas balance API.");

            var trimmed = body.Trim();
            if (trimmed.StartsWith("{") || trimmed.StartsWith("["))
            {
                JToken root;
                try { root = JToken.Parse(trimmed); }
                catch (JsonException) { throw new Exception("Automas balance error: " + Trim(trimmed)); }

                if (root is JObject obj)
                {
                    var status = ReadStatus(obj);
                    if (status.HasValue && status.Value != 0)
                        throw new Exception("Sms sending was failed. Because: " + ErrorText(status.Value));

                    foreach (var name in new[] { "response", "balance", "Balance", "credit", "credits" })
                    {
                        if (obj[name] == null) continue;
                        var token = obj[name];
                        if (token is JObject inner)
                        {
                            status = ReadStatus(inner);
                            if (status.HasValue && status.Value != 0)
                                throw new Exception("Sms sending was failed. Because: " + ErrorText(status.Value));
                            foreach (var n2 in new[] { "balance", "Balance", "credit", "credits", "response" })
                            {
                                if (TryParseAmount(inner[n2], out var innerAmt))
                                    return innerAmt;
                            }
                        }
                        if (TryParseAmount(token, out var amount))
                            return amount;
                    }
                }
                else if (TryParseAmount(root, out var rootAmt))
                    return rootAmt;

                throw new Exception("Automas balance error: " + Trim(trimmed));
            }

            if (TryParseAmount(trimmed, out var plain))
                return plain;

            throw new Exception("Automas balance error: " + Trim(trimmed));
        }

        private static bool TryParseAmount(JToken token, out int amount)
        {
            amount = 0;
            if (token == null || token.Type == JTokenType.Object || token.Type == JTokenType.Array)
                return false;
            return TryParseAmount(token.ToString(), out amount);
        }

        private static bool TryParseAmount(string text, out int amount)
        {
            amount = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;
            var numeric = new string(text.Where(c => char.IsDigit(c) || c == '.').ToArray());
            if (string.IsNullOrEmpty(numeric)) return false;
            if (!double.TryParse(numeric, System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out var value))
                return false;
            amount = (int)Math.Floor(value);
            return true;
        }

        public string SendSms(string massage, string number, string senderId = null)
        {
            EnsureConfigured();

            var parameters = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("apikey", ApiKey),
                new KeyValuePair<string, string>("sender", string.IsNullOrWhiteSpace(senderId) ? SenderId : senderId),
                new KeyValuePair<string, string>("msisdn", NormalizePhoneNumber(number)),
                new KeyValuePair<string, string>("smstext", massage ?? string.Empty)
            };
            if (RequiresUnicode(massage))
                parameters.Add(new KeyValuePair<string, string>("smsformat", "8"));

            var query = string.Join("&", parameters.Select(p => p.Key + "=" + Uri.EscapeDataString(p.Value ?? string.Empty)));
            var request = (HttpWebRequest)WebRequest.Create(new Uri(HostUrl + "smsapiv3?" + query));
            request.Method = "GET";
            request.Timeout = 30000;

            string body;
            int httpStatus;
            try
            {
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    httpStatus = (int)response.StatusCode;
                    body = ReadBody(response);
                }
            }
            catch (WebException e)
            {
                if (e.Response == null) throw;
                using (var response = (HttpWebResponse)e.Response)
                {
                    httpStatus = (int)response.StatusCode;
                    body = ReadBody(response);
                }
            }

            return ParseSendResponse(body, httpStatus);
        }

        public void SendSmsMultiple(IEnumerable<SendSmsModel> smsList)
        {
            foreach (var smsModel in smsList)
            {
                SendSms(smsModel.Text, smsModel.Number);
            }
        }

        private static string ReadBody(WebResponse response)
        {
            var stream = response.GetResponseStream();
            if (stream == null) throw new Exception("Response stream found null.");
            using (var reader = new StreamReader(stream, Encoding.UTF8))
                return reader.ReadToEnd()?.Trim();
        }

        /// <summary>Returns message id on success; throws with readable reason on failure.</summary>
        internal static string ParseSendResponse(string body, int httpStatus)
        {
            if (string.IsNullOrWhiteSpace(body))
                throw new Exception(httpStatus >= 200 && httpStatus < 300
                    ? "Empty response from Automas SMS service."
                    : "Automas SMS HTTP " + httpStatus + ".");

            if (!body.StartsWith("{") && !body.StartsWith("["))
                throw new Exception("Automas SMS error: " + Trim(body));

            JToken root;
            try { root = JToken.Parse(body); }
            catch (JsonException) { throw new Exception("Automas SMS error: " + Trim(body)); }

            var payload = root is JObject obj && obj["response"] != null ? obj["response"] : root;
            JToken first;
            if (payload is JArray arr)
            {
                if (arr.Count == 0) throw new Exception("Automas response has no message data.");
                first = arr[0];
            }
            else first = payload;

            int? status = null;
            if (first is JObject fo) status = ReadStatus(fo);
            else if (first.Type == JTokenType.Integer || first.Type == JTokenType.String)
                status = int.TryParse(first.ToString(), out var n) ? n : (int?)null;
            if (status == null && root is JObject ro) status = ReadStatus(ro);

            if (status == null) throw new Exception("Automas SMS error: " + Trim(body));
            if (status.Value != 0) throw new Exception("Sms sending was failed. Because: " + ErrorText(status.Value));

            var id = (first as JObject)?["id"]?.ToString() ?? (first as JObject)?["sid"]?.ToString();
            return string.IsNullOrWhiteSpace(id) ? "Sent" : id;
        }

        private static int? ReadStatus(JObject obj)
        {
            var v = obj["status"];
            if (v == null) return null;
            return int.TryParse(v.ToString(), out var n) ? n : (int?)null;
        }

        internal static string ErrorText(int code)
        {
            switch (code)
            {
                case 101: return "Invalid message length (101)";
                case 102: return "Sender ID not valid (102)";
                case 103: return "Authentication failed (103)";
                case 104: return "Invalid user (104)";
                case 105: return "Invalid mobile number (105)";
                case 106: return "Incorrect API key (106)";
                case 107: return "Automas account suspended (107)";
                case 108: return "Server IP address not allowed (108)";
                case 109:
                case 2400: return "API access not allowed (" + code + ")";
                case 110: return "Number is on Do Not Disturb list (110)";
                case 111: return "Spam word detected in message (111)";
                case 1000: return "Insufficient Automas balance (1000)";
                case 2300: return "Destination route issue (2300)";
                case 3300: return "Automas system error (3300)";
                case 2000:
                case 3000:
                case 4000: return "Destination provider unavailable (" + code + ")";
                default: return "Automas status " + code;
            }
        }

        internal static string NormalizePhoneNumber(string number)
        {
            if (string.IsNullOrWhiteSpace(number))
                throw new Exception("Invalid mobile number.");

            var digits = Regex.Replace(number.Trim(), @"[^\d]", string.Empty);
            if (digits.StartsWith("880") && digits.Length == 13) return digits;
            if (digits.StartsWith("01") && digits.Length == 11) return "88" + digits;
            if (digits.Length == 10 && digits.StartsWith("1")) return "880" + digits;

            throw new Exception("Invalid mobile number format for Automas: " + number);
        }

        private static bool RequiresUnicode(string message)
        {
            return !string.IsNullOrEmpty(message) && message.Any(c => c > 127);
        }

        private static string Trim(string s)
        {
            return s.Length > 300 ? s.Substring(0, 300) + "..." : s;
        }
    }
}
