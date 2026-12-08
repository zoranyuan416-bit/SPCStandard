using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;

namespace SPC_Test
{
    /// <summary>
    /// SPC 服务客户端。
    /// 目标框架：.NET Framework 4.8 / C# 7.3。
    /// 移植时需要引用：System.Net.Http、System.Runtime.Serialization。
    /// </summary>
    public sealed class SpcClient : IDisposable
    {
        private readonly HttpClient _httpClient;
        private readonly bool _disposeHttpClient;

        public SpcClient(string serverUrl, string apiKey)
            : this(serverUrl, apiKey, TimeSpan.FromSeconds(15))
        {
        }

        public SpcClient(string serverUrl, string apiKey, TimeSpan timeout)
        {
            if (string.IsNullOrWhiteSpace(serverUrl)) throw new ArgumentException("SPC 服务器地址不能为空。", "serverUrl");
            if (string.IsNullOrWhiteSpace(apiKey)) throw new ArgumentException("SPC API Key 不能为空。", "apiKey");

            _httpClient = new HttpClient();
            _disposeHttpClient = true;
            ConfigureHttpClient(_httpClient, serverUrl, apiKey, timeout);
        }

        public SpcClient(HttpClient httpClient, string serverUrl, string apiKey)
            : this(httpClient, serverUrl, apiKey, TimeSpan.FromSeconds(15))
        {
        }

        public SpcClient(HttpClient httpClient, string serverUrl, string apiKey, TimeSpan timeout)
        {
            if (httpClient == null) throw new ArgumentNullException("httpClient");
            if (string.IsNullOrWhiteSpace(serverUrl)) throw new ArgumentException("SPC 服务器地址不能为空。", "serverUrl");
            if (string.IsNullOrWhiteSpace(apiKey)) throw new ArgumentException("SPC API Key 不能为空。", "apiKey");

            _httpClient = httpClient;
            _disposeHttpClient = false;
            ConfigureHttpClient(_httpClient, serverUrl, apiKey, timeout);
        }

        public bool TryGetMachineStatusByName(string machineName, out SpcMachineStatus status, out string error)
        {
            status = null;
            return TryGetMachineStatusRawJsonByName(machineName, out var json, out error)
                && TryDeserializeJson(json, out status, out error);
        }

        public bool TryGetMachineStatusResponseByName(string machineName, out SpcMachineStatusResponse response, out string error)
        {
            response = null;
            if (!TryGetMachineStatusRawJsonByName(machineName, out var json, out error)
                || !TryDeserializeJson(json, out SpcMachineStatus status, out error)) return false;

            response = new SpcMachineStatusResponse(status, json);
            return true;
        }

        public bool TryGetMachineStatusById(int machineId, out SpcMachineStatus status, out string error)
        {
            status = null;
            if (machineId <= 0)
            {
                error = "机台 ID 必须大于 0。";
                return false;
            }

            return TryGetRawJson("api/machines/" + machineId + "/spc-status", out var json, out error)
                && TryDeserializeJson(json, out status, out error);
        }

        public bool TryGetAllMachineStatus(out List<SpcMachineStatus> statuses, out string error)
        {
            statuses = null;
            return TryGetRawJson("api/machines/spc-status", out var json, out error)
                && TryDeserializeJson(json, out statuses, out error);
        }

        public bool TryGetMachineStatusRawJsonByName(string machineName, out string json, out string error)
        {
            if (string.IsNullOrWhiteSpace(machineName))
            {
                json = null;
                error = "机台号不能为空。";
                return false;
            }

            string path;
            try
            {
                path = "api/machines/by-name/spc-status?name=" + Uri.EscapeDataString(machineName.Trim());
            }
            catch (UriFormatException)
            {
                json = null;
                error = "机台号格式无效或过长。";
                return false;
            }

            return TryGetRawJson(path, out json, out error);
        }

        public static string FormatMachineStatus(SpcMachineStatus status)
        {
            if (status == null) return string.Empty;

            var builder = new StringBuilder();
            builder.AppendLine("SPC STATUS RESULT");
            builder.AppendLine("-----------------");
            builder.AppendLine("Machine：" + status.Name);
            builder.AppendLine("Status：" + status.Status);
            builder.AppendLine("Active：" + status.IsActive);
            builder.AppendLine("Expire At：" + FormatUtc(status.ExpireAt));
            builder.AppendLine("Remaining Seconds：" + status.RemainingSeconds);
            builder.AppendLine("Last Test ID：" + (status.LastTestId.HasValue ? status.LastTestId.Value.ToString() : string.Empty));
            builder.AppendLine();
            builder.AppendLine("NG ITEMS");
            builder.AppendLine("--------");

            if (status.NgItems == null || status.NgItems.Count == 0)
            {
                builder.AppendLine("None");
            }
            else
            {
                for (var i = 0; i < status.NgItems.Count; i++)
                {
                    var item = status.NgItems[i];
                    builder.AppendLine("NG Item #" + (i + 1));
                    builder.AppendLine("  Item Name     : " + item.ItemName);
                    builder.AppendLine("  Actual        : " + NullableDecimalToString(item.Actual));
                    builder.AppendLine("  Lower         : " + item.Lower);
                    builder.AppendLine("  Upper         : " + item.Upper);
                    builder.AppendLine("  Unit          : " + item.Unit);
                    builder.AppendLine("  Standard Part : " + item.StandardPart);
                    builder.AppendLine("  Test Nest     : " + item.TestNest);
                    builder.AppendLine("  Temperature   : " + item.Temperature);
                    builder.AppendLine("  Status        : " + item.Status);
                }
            }

            return builder.ToString();
        }

        public void Dispose()
        {
            if (_disposeHttpClient && _httpClient != null)
            {
                _httpClient.Dispose();
            }
        }

        private static void ConfigureHttpClient(HttpClient httpClient, string serverUrl, string apiKey, TimeSpan timeout)
        {
            var baseUrl = serverUrl.Trim().TrimEnd('/') + "/";
            httpClient.BaseAddress = new Uri(baseUrl, UriKind.Absolute);
            httpClient.Timeout = timeout;

            if (httpClient.DefaultRequestHeaders.Contains("X-SPC-API-KEY"))
            {
                httpClient.DefaultRequestHeaders.Remove("X-SPC-API-KEY");
            }

            httpClient.DefaultRequestHeaders.Add("X-SPC-API-KEY", apiKey.Trim());
        }

        private bool TryGetRawJson(string relativeUrl, out string json, out string error)
        {
            json = null;
            try
            {
                // .NET Framework 4.8 的 HttpClient 没有同步发送接口，在这里等待请求完成后再返回结果。
                using (var response = _httpClient.GetAsync(relativeUrl).GetAwaiter().GetResult())
                {
                    switch (response.StatusCode)
                    {
                        case HttpStatusCode.NotFound:
                            error = "SPC 未找到指定机台（HTTP 404）。";
                            return false;
                        case HttpStatusCode.Unauthorized:
                        case HttpStatusCode.Forbidden:
                            error = "SPC 认证失败，请检查 API Key（HTTP " + (int)response.StatusCode + "）。";
                            return false;
                    }

                    if (!response.IsSuccessStatusCode)
                    {
                        error = "SPC 请求失败，HTTP " + (int)response.StatusCode + "。";
                        return false;
                    }

                    var content = response.Content?.ReadAsStringAsync().GetAwaiter().GetResult();
                    if (string.IsNullOrWhiteSpace(content))
                    {
                        error = "SPC 返回内容为空。";
                        return false;
                    }

                    json = content;
                    error = null;
                    return true;
                }
            }
            catch (OperationCanceledException)
            {
                error = "SPC 请求超时或已取消。";
                return false;
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is IOException || ex is InvalidOperationException || ex is UriFormatException)
            {
                error = "SPC 请求失败：" + ex.Message;
                return false;
            }
        }

        private static bool TryDeserializeJson<T>(string json, out T value, out string error) where T : class
        {
            value = null;
            try
            {
                var serializer = new DataContractJsonSerializer(typeof(T), new DataContractJsonSerializerSettings
                {
                    DateTimeFormat = new DateTimeFormat("yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK")
                });

                using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                {
                    value = (T)serializer.ReadObject(stream);
                }
            }
            catch (Exception ex) when (ex is SerializationException || ex is XmlException || ex is FormatException || ex is OverflowException)
            {
                error = "SPC 返回 JSON 解析失败。";
                return false;
            }

            error = value == null ? "SPC 返回的 JSON 没有结果。" : null;
            return value != null;
        }

        private static string FormatUtc(DateTime? value)
        {
            return value.HasValue ? value.Value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ") : string.Empty;
        }

        private static string NullableDecimalToString(decimal? value)
        {
            return value.HasValue ? value.Value.ToString() : string.Empty;
        }
    }

    public sealed class SpcMachineStatusResponse
    {
        public SpcMachineStatusResponse(SpcMachineStatus status, string rawJson)
        {
            Status = status;
            RawJson = rawJson;
        }

        public SpcMachineStatus Status { get; private set; }
        public string RawJson { get; private set; }
    }

    [DataContract]
    public sealed class SpcMachineStatus
    {
        [DataMember(Name = "machineId")]
        public int MachineId { get; set; }

        [DataMember(Name = "name")]
        public string Name { get; set; }

        [DataMember(Name = "line")]
        public string Line { get; set; }

        [DataMember(Name = "isActive")]
        public bool IsActive { get; set; }

        [DataMember(Name = "status")]
        public string Status { get; set; }

        [DataMember(Name = "lastTestId")]
        public long? LastTestId { get; set; }

        [DataMember(Name = "expireAt")]
        public DateTime? ExpireAt { get; set; }

        [DataMember(Name = "serverTime")]
        public DateTime ServerTime { get; set; }

        [DataMember(Name = "remainingSeconds")]
        public long RemainingSeconds { get; set; }

        [DataMember(Name = "temperatures")]
        public List<SpcTemperatureStatus> Temperatures { get; set; }

        [DataMember(Name = "ngItems")]
        public List<SpcNgItem> NgItems { get; set; }
    }

    [DataContract]
    public sealed class SpcTemperatureStatus
    {
        [DataMember(Name = "temperature")]
        public decimal Temperature { get; set; }

        [DataMember(Name = "status")]
        public string Status { get; set; }

        [DataMember(Name = "lastTestId")]
        public long? LastTestId { get; set; }

        [DataMember(Name = "expireAt")]
        public DateTime? ExpireAt { get; set; }

        [DataMember(Name = "isEnabled")]
        public bool IsEnabled { get; set; }

        [DataMember(Name = "testNest")]
        public string TestNest { get; set; }
    }

    [DataContract]
    public sealed class SpcNgItem
    {
        [DataMember(Name = "itemName")]
        public string ItemName { get; set; }

        [DataMember(Name = "itemCode")]
        public string ItemCode { get; set; }

        [DataMember(Name = "unit")]
        public string Unit { get; set; }

        [DataMember(Name = "actual")]
        public decimal? Actual { get; set; }

        [DataMember(Name = "lower")]
        public decimal Lower { get; set; }

        [DataMember(Name = "upper")]
        public decimal Upper { get; set; }

        [DataMember(Name = "standardPart")]
        public string StandardPart { get; set; }

        [DataMember(Name = "testNest")]
        public string TestNest { get; set; }

        [DataMember(Name = "temperature")]
        public decimal Temperature { get; set; }

        [DataMember(Name = "status")]
        public string Status { get; set; }
    }
}
