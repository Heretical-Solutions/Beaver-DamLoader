using System;

using HereticalSolutions.BeaverDamLoader.Services.Formatting;

using NUnit.Framework;

namespace HereticalSolutions.BeaverDamLoader.Tests.Services
{
	/// <summary>
	/// Formatting tests for the value presentation rules (design 7.2, spec 3.4).
	/// </summary>
	[TestFixture]
	[Category("Unit")]
	public sealed class TransferFormattingTests
	{
		[TestCase(0, "0 B")]
		[TestCase(1, "1 B")]
		[TestCase(1023, "1023 B")]
		[TestCase(1024, "1.0 KiB")]
		[TestCase(1536, "1.5 KiB")]
		[TestCase(1048576, "1.0 MiB")]
		[TestCase(4 * 1024 * 1024, "4.0 MiB")]
		[TestCase(1073741824, "1.0 GiB")]
		[TestCase(256 * 1024, "256.0 KiB")]
		public void Bytes_UseBinaryUnitsWithOneDecimalAboveOneKiB(long bytes, string expected)
		{
			Assert.That(TransferFormatting.FormatBytes(bytes), Is.EqualTo(expected));
		}

		[TestCase(-1)]
		[TestCase(long.MinValue)]
		public void NegativeByteCounts_AreUnknownNotZero(long bytes)
		{
			Assert.That(TransferFormatting.FormatBytes(bytes), Is.EqualTo(TransferFormatting.Unknown));
		}

		[TestCase(0, "0 bytes")]
		[TestCase(1234567, "1,234,567 bytes")]
		[TestCase(-1, "unknown size")]
		public void ExactByteCounts_AreCopyable(long bytes, string expected)
		{
			Assert.That(TransferFormatting.FormatBytesExact(bytes), Is.EqualTo(expected));
		}

		[TestCase(512.0, "512 B/s")]
		[TestCase(1000.0, "1.0 kB/s")]
		[TestCase(1500000.0, "1.5 MB/s")]
		[TestCase(2000000000.0, "2.0 GB/s")]
		public void Speeds_UseDecimalUnits(double bytesPerSecond, string expected)
		{
			Assert.That(TransferFormatting.FormatSpeed(bytesPerSecond), Is.EqualTo(expected));
		}

		[TestCase(null)]
		[TestCase(0.0)]
		[TestCase(-1.0)]
		[TestCase(double.NaN)]
		[TestCase(double.PositiveInfinity)]
		public void NonMeaningfulSpeeds_AreUnknown(double? bytesPerSecond)
		{
			Assert.That(TransferFormatting.FormatSpeed(bytesPerSecond), Is.EqualTo(TransferFormatting.Unknown));
		}

		[TestCase(null, TransferFormatting.Unknown)]
		[TestCase(0, "00:00")]
		[TestCase(90, "01:30")]
		[TestCase(600, "10:00")]
		[TestCase(3600, "1:00:00")]
		[TestCase(3661, "1:01:01")]
		[TestCase(-5, TransferFormatting.Unknown)]
		public void Eta_FormatsSecondsAndHours(long? seconds, string expected)
		{
			TimeSpan? value = seconds.HasValue
				? TimeSpan.FromSeconds(seconds.Value)
				: (TimeSpan?)null;

			Assert.That(TransferFormatting.FormatEta(value), Is.EqualTo(expected));
		}

		[TestCase(0, 100, "0%")]
		[TestCase(42, 100, "42%")]
		[TestCase(50, 100, "50%")]
		[TestCase(505, 1000, "51%")]
		[TestCase(100, 100, "100%")]
		[TestCase(1024, 1024, "100%")]
		public void Percent_RoundsAwayFromZeroForDeterminateTransfers(
			long bytes,
			long total,
			string expected)
		{
			Assert.That(TransferFormatting.FormatPercent(bytes, total), Is.EqualTo(expected));
		}

		[TestCase(-1, 100)]
		[TestCase(0, -1)]
		[TestCase(0, 0)]
		[TestCase(1024, -1)]
		[TestCase(-1, -1)]
		public void IndeterminateProgress_ShowsPlaceholder(long bytes, long total)
		{
			Assert.That(TransferFormatting.FormatPercent(bytes, total), Is.EqualTo(TransferFormatting.Unknown));
			Assert.That(TransferFormatting.IsDeterminate(bytes, total), Is.False);
		}

		[TestCase(1024, 4096, true)]
		[TestCase(0, 4096, true)]
		[TestCase(1024, 0, false)]
		[TestCase(-1, 4096, false)]
		[TestCase(1024, -1, false)]
		public void Determinacy_RequiresNonnegativeProgressAndAPositiveTotal(
			long bytes,
			long total,
			bool expected)
		{
			Assert.That(TransferFormatting.IsDeterminate(bytes, total), Is.EqualTo(expected));
		}

		[Test]
		public void IndeterminateCounter_StillShowsTheCommittedByteCount()
		{
			// Spec 3.4: an indeterminate transfer still reports how many bytes it committed.
			Assert.That(
				TransferFormatting.FormatProgressCounter(128 * 1024, -1),
				Is.EqualTo("128.0 KiB / " + TransferFormatting.Unknown));
		}

		[Test]
		public void DeterminateCounter_ShowsBothValues()
		{
			Assert.That(
				TransferFormatting.FormatProgressCounter(1024 * 1024, 4 * 1024 * 1024),
				Is.EqualTo("1.0 MiB / 4.0 MiB"));
		}

		[Test]
		public void NegativeIndeterminateCounter_ClampsToZeroBytes()
		{
			Assert.That(
				TransferFormatting.FormatProgressCounter(-1, -1),
				Is.EqualTo("0 B / " + TransferFormatting.Unknown));
		}

		[Test]
		public void Timestamps_AreUtcAndSortable()
		{
			var value = new DateTimeOffset(2026, 11, 29, 3, 5, 33, TimeSpan.Zero);

			Assert.That(
				TransferFormatting.FormatTimestamp(value),
				Is.EqualTo("2026-11-29 03:05:33 UTC"));

			Assert.That(
				TransferFormatting.FormatTimestamp(null),
				Is.EqualTo(TransferFormatting.Unknown));
		}

		[Test]
		public void Timestamps_NormalizeNonUtcOffsetsToUtc()
		{
			var value = new DateTimeOffset(2026, 11, 29, 8, 0, 0, TimeSpan.FromHours(5));

			Assert.That(
				TransferFormatting.FormatTimestamp(value),
				Is.EqualTo("2026-11-29 03:00:00 UTC"));
		}

		[TestCase(10, "just now")]
		[TestCase(120, "2 min ago")]
		[TestCase(3000, "50 min ago")]
		[TestCase(7200, "2 h ago")]
		[TestCase(172800, "2 d ago")]
		public void RelativeAge_IsConcise(int secondsAgo, string expected)
		{
			var now = new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

			var then = now.AddSeconds(-secondsAgo);

			Assert.That(TransferFormatting.FormatRelativeAge(then, now), Is.EqualTo(expected));
		}

		[Test]
		public void FutureTimestamps_ReadAsJustNow()
		{
			var now = new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

			Assert.That(
				TransferFormatting.FormatRelativeAge(now.AddMinutes(5), now),
				Is.EqualTo("just now"));
		}
	}
}
