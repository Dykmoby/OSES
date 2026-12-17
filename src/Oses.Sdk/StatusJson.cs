using System.Text.Json.Serialization;

namespace Oses.Sdk;

internal sealed class StatusDto
{
    [JsonPropertyName("time")] public string? Time { get; set; }
    [JsonPropertyName("tz")] public string? Tz { get; set; }
    [JsonPropertyName("wifi")] public WifiDto? Wifi { get; set; }
    [JsonPropertyName("battery")] public BatteryDto? Battery { get; set; }
    [JsonPropertyName("error")] public string? Error { get; set; }
}

internal sealed class WifiDto
{
    [JsonPropertyName("state")] public string? State { get; set; }
    [JsonPropertyName("ssid")] public string? Ssid { get; set; }
    [JsonPropertyName("signal")] public int? Signal { get; set; }
}

internal sealed class BatteryDto
{
    [JsonPropertyName("percent")] public double? Percent { get; set; }
    [JsonPropertyName("charging")] public bool? Charging { get; set; }
}

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip)]
[JsonSerializable(typeof(StatusDto))]
internal sealed partial class SdkJsonContext : JsonSerializerContext
{
}
