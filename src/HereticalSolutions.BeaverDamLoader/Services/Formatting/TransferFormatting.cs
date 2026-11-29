using System;
using System.Globalization;

namespace HereticalSolutions.BeaverDamLoader.Services.Formatting
{
	/// <summary>
	/// Human-readable transfer values (design 7.2). Every formatter has an explicit
	/// indeterminate form so an unknown size can never be mistaken for a zero-byte transfer.
	/// </summary>
	public static class TransferFormatting
	{
		/// <summary>Placeholder shown when a value is unknown.</summary>
		public const string Unknown = "—";

		private const long Kibi = 1024L;

		private const long Mebi = 1024L * 1024L;

		private const long Gibi = 1024L * 1024L * 1024L;

		private const long DecimalKilo = 1000L;

		private const long DecimalMega = 1000L * 1000L;

		private const long DecimalGiga = 1000L * 1000L * 1000L;

		/// <summary>
		/// Formats a byte count in binary units with one decimal place, integers below one KiB.
		/// A negative count means "unknown" and renders as <see cref="Unknown"/>.
		/// </summary>
		public static string FormatBytes(long bytes)
		{
			if (bytes < 0)
				return Unknown;

			if (bytes < Kibi)
				return bytes.ToString(CultureInfo.InvariantCulture) + " B";

			if (bytes < Mebi)
				return Scaled(bytes, Kibi) + " KiB";

			if (bytes < Gibi)
				return Scaled(bytes, Mebi) + " MiB";

			return Scaled(bytes, Gibi) + " GiB";
		}

		/// <summary>Formats an exact, copyable byte count.</summary>
		public static string FormatBytesExact(long bytes)
		{
			if (bytes < 0)
				return "unknown size";

			return bytes.ToString("N0", CultureInfo.InvariantCulture) + " bytes";
		}

		/// <summary>
		/// Formats a throughput rate in decimal units, matching the design's <c>1.5 MB/s</c>
		/// shape. A null or non-positive rate is not meaningful and renders as
		/// <see cref="Unknown"/>.
		/// </summary>
		public static string FormatSpeed(double? bytesPerSecond)
		{
			if (!bytesPerSecond.HasValue
				|| bytesPerSecond.Value <= 0d
				|| double.IsNaN(bytesPerSecond.Value)
				|| double.IsInfinity(bytesPerSecond.Value))
				return Unknown;

			double rate = bytesPerSecond.Value;

			if (rate < DecimalKilo)
				return rate.ToString("0", CultureInfo.InvariantCulture) + " B/s";

			if (rate < DecimalMega)
				return ScaledDecimal(rate, DecimalKilo) + " kB/s";

			if (rate < DecimalGiga)
				return ScaledDecimal(rate, DecimalMega) + " MB/s";

			return ScaledDecimal(rate, DecimalGiga) + " GB/s";
		}

		/// <summary>
		/// Formats elapsed remaining time as <c>mm:ss</c>, extending to <c>h:mm:ss</c> past one
		/// hour. Null or non-finite means the estimate is not meaningful.
		/// </summary>
		public static string FormatEta(TimeSpan? remaining)
		{
			if (!remaining.HasValue || double.IsNaN(remaining.Value.TotalSeconds)
				|| remaining.Value.TotalSeconds < 0d
				|| double.IsPositiveInfinity(remaining.Value.TotalSeconds))
			{
				return Unknown;
			}

			TimeSpan value = remaining.Value;

			int totalSeconds = (int)Math.Round(value.TotalSeconds);

			if (totalSeconds < 0)
				totalSeconds = 0;

			int hours = totalSeconds / 3600;

			int minutes = (totalSeconds % 3600) / 60;

			int seconds = totalSeconds % 60;

			if (hours > 0)
			{
				return string.Format(
					CultureInfo.InvariantCulture,
					"{0}:{1:00}:{2:00}",
					hours,
					minutes,
					seconds);
			}

			return string.Format(
				CultureInfo.InvariantCulture,
				"{0:00}:{1:00}",
				minutes,
				seconds);
		}

		/// <summary>
		/// Formats determinate progress as a whole percentage. Returns <see cref="Unknown"/>
		/// for indeterminate transfers, including a zero-length total.
		/// </summary>
		public static string FormatPercent(long bytesDownloaded, long totalBytes)
		{
			if (!IsDeterminate(bytesDownloaded, totalBytes))
				return Unknown;

			double ratio = (double)bytesDownloaded / totalBytes;

			int percent = (int)Math.Round(ratio * 100d, MidpointRounding.AwayFromZero);

			if (percent < 0)
				percent = 0;

			if (percent > 100)
				percent = 100;

			return percent.ToString(CultureInfo.InvariantCulture) + "%";
		}

		/// <summary>
		/// True only for a nonnegative known progress over a positive known total. Everything
		/// else — including a negative byte count — is indeterminate (spec 3.4, 7.2).
		/// </summary>
		public static bool IsDeterminate(long bytesDownloaded, long totalBytes)
		{
			return bytesDownloaded >= 0 && totalBytes > 0;
		}

		/// <summary>
		/// Formats the byte counter shown beside progress. Indeterminate transfers still get
		/// their exact committed byte count.
		/// </summary>
		public static string FormatProgressCounter(long bytesDownloaded, long totalBytes)
		{
			if (!IsDeterminate(bytesDownloaded, totalBytes))
				return FormatBytes(bytesDownloaded < 0 ? 0 : bytesDownloaded) + " / " + Unknown;

			return FormatBytes(bytesDownloaded) + " / " + FormatBytes(totalBytes);
		}

		/// <summary>Formats a UTC timestamp for the Details tab.</summary>
		public static string FormatTimestamp(DateTimeOffset? value)
		{
			if (!value.HasValue)
				return Unknown;

			return value.Value.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture);
		}

		/// <summary>Formats a relative age such as <c>just now</c> or <c>4 min ago</c>.</summary>
		public static string FormatRelativeAge(DateTimeOffset timestampUtc, DateTimeOffset nowUtc)
		{
			TimeSpan delta = nowUtc - timestampUtc;

			if (delta.TotalSeconds < 0)
				return "just now";

			if (delta.TotalSeconds < 45)
				return "just now";

			if (delta.TotalMinutes < 60)
				return ((int)delta.TotalMinutes).ToString(CultureInfo.InvariantCulture) + " min ago";

			if (delta.TotalHours < 24)
				return ((int)delta.TotalHours).ToString(CultureInfo.InvariantCulture) + " h ago";

			if (delta.TotalDays < 7)
				return ((int)delta.TotalDays).ToString(CultureInfo.InvariantCulture) + " d ago";

			return timestampUtc.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
		}

		private static string Scaled(long bytes, long unit)
		{
			return ((double)bytes / unit).ToString("0.0", CultureInfo.InvariantCulture);
		}

		private static string ScaledDecimal(double value, double unit)
		{
			return (value / unit).ToString("0.0", CultureInfo.InvariantCulture);
		}
	}
}
