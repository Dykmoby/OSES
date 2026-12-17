namespace Oses.Sdk;

/// <summary>Wi-Fi state. <see cref="State"/>: <c>connected</c>, <c>disconnected</c> or <c>unavailable</c>.</summary>
public sealed record OsesWifi(string State, string? Ssid, int? Signal);

/// <summary>Battery state; <see cref="Charging"/> is null when the sensor cannot tell.</summary>
public sealed record OsesBattery(int Percent, bool? Charging);

/// <summary>What the status daemon reports. <see cref="Battery"/> is null when there is no fuel gauge.</summary>
public sealed record OsesStatus(DateTimeOffset Time, string? TimeZone, OsesWifi Wifi, OsesBattery? Battery);
