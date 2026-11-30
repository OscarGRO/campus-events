namespace CampusEvents.Services;

/// <summary>
/// A TimeProvider whose "local" time is an explicitly configured application zone rather than the host's zone.
/// Every existing caller of GetLocalNow() (controllers, services, Razor views) then uses the approved zone.
/// </summary>
public sealed class ZonedTimeProvider : TimeProvider
{
	private readonly TimeZoneInfo _zone;
	private readonly TimeProvider _utcSource;

	public ZonedTimeProvider(TimeZoneInfo zone, TimeProvider? utcSource = null)
	{
		_zone = zone;
		_utcSource = utcSource ?? TimeProvider.System;
	}

	public override TimeZoneInfo LocalTimeZone => _zone;

	public override DateTimeOffset GetUtcNow() => _utcSource.GetUtcNow();

	public override long GetTimestamp() => _utcSource.GetTimestamp();

	public override long TimestampFrequency => _utcSource.TimestampFrequency;
}

public static class ApplicationClock
{
	public const string TimeZoneSettingKey = "Cems:TimeZoneId";

	/// <summary>
	/// Builds the application clock once at startup and fails fast on a missing (Production) or invalid zone ID.
	/// Development and test hosts without the setting keep the machine's local zone, as in Lessons 1–8.
	/// </summary>
	public static TimeProvider Create(IConfiguration configuration, IHostEnvironment environment)
	{
		var zoneId = configuration[TimeZoneSettingKey];

		if (string.IsNullOrWhiteSpace(zoneId))
		{
			if (environment.IsProduction())
			{
				throw new InvalidOperationException(
					$"Configure '{TimeZoneSettingKey}' with the approved application time zone before starting in Production.");
			}

			return TimeProvider.System;
		}

		// Throws TimeZoneNotFoundException / InvalidTimeZoneException for an unknown ID, stopping startup.
		return new ZonedTimeProvider(TimeZoneInfo.FindSystemTimeZoneById(zoneId.Trim()));
	}
}
