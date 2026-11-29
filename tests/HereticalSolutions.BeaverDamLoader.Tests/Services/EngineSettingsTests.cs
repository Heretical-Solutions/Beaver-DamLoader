using System;
using System.Collections.Generic;
using System.Linq;

using HereticalSolutions.BeaverDamLoader.Models;

using HereticalSolutions.Networking.FileTransfer;

using NUnit.Framework;

namespace HereticalSolutions.BeaverDamLoader.Tests.Services
{
	/// <summary>
	/// Engine settings tests: defaults sourced from the packaged engine, range validation, and
	/// faithful projection into <see cref="FileTransferSettings"/> (spec 4.5, 11).
	/// </summary>
	[TestFixture]
	[Category("Unit")]
	public sealed class EngineSettingsTests
	{
		[Test]
		public void Defaults_MatchThePackagedEngineExactly()
		{
			var engine = new FileTransferSettings();

			EngineSettings settings = EngineSettings.FromEngineDefaults();

			Assert.That(settings.ChunkSizeBytes, Is.EqualTo(engine.ChunkSizeBytes));
			Assert.That(settings.MaxChannels, Is.EqualTo(engine.MaxChannels));
			Assert.That(settings.IoBufferSize, Is.EqualTo(engine.IoBufferSize));
			Assert.That(settings.MaxChunkRetries, Is.EqualTo(engine.MaxChunkRetries));
			Assert.That(settings.MaxRetryDelayMs, Is.EqualTo(engine.MaxRetryDelayMs));
			Assert.That(settings.ConnectTimeoutMs, Is.EqualTo(engine.ConnectTimeoutMs));
			Assert.That(settings.AllowStreamFallback, Is.EqualTo(engine.AllowStreamFallback));
			Assert.That(settings.WriteCheckpoints, Is.EqualTo(engine.WriteCheckpoints));
			Assert.That(settings.CheckpointMinIntervalMs, Is.EqualTo(engine.CheckpointMinIntervalMs));
			Assert.That(settings.UserAgent, Is.EqualTo(engine.UserAgent));
			Assert.That(settings.ChecksumType, Is.EqualTo(engine.ChecksumType));
		}

		[Test]
		public void Defaults_AreValid()
		{
			EngineSettings settings = EngineSettings.FromEngineDefaults();

			Assert.That(settings.Validate(), Is.Empty);
			Assert.That(settings.IsValid, Is.True);
		}

		[Test]
		public void DefaultChecksumType_IsSha256()
		{
			Assert.That(
				EngineSettings.FromEngineDefaults().ChecksumType,
				Is.EqualTo(EChecksumType.Sha256));
		}

		[Test]
		public void Projection_RoundTripsEveryField()
		{
			EngineSettings settings = EngineSettings.FromEngineDefaults();

			settings.ChunkSizeBytes = 1024 * 1024;
			settings.MaxChannels = 2;
			settings.IoBufferSize = 64 * 1024;
			settings.MaxChunkRetries = 5;
			settings.MaxRetryDelayMs = 1234;
			settings.ConnectTimeoutMs = 4321;
			settings.AllowStreamFallback = false;
			settings.WriteCheckpoints = false;
			settings.CheckpointMinIntervalMs = 0;
			settings.UserAgent = string.Empty;
			settings.ChecksumType = EChecksumType.None;

			FileTransferSettings projected = settings.ToFileTransferSettings();

			Assert.That(projected.ChunkSizeBytes, Is.EqualTo(1024 * 1024));
			Assert.That(projected.MaxChannels, Is.EqualTo(2));
			Assert.That(projected.IoBufferSize, Is.EqualTo(64 * 1024));
			Assert.That(projected.MaxChunkRetries, Is.EqualTo(5));
			Assert.That(projected.MaxRetryDelayMs, Is.EqualTo(1234));
			Assert.That(projected.ConnectTimeoutMs, Is.EqualTo(4321));
			Assert.That(projected.AllowStreamFallback, Is.False);
			Assert.That(projected.WriteCheckpoints, Is.False);
			Assert.That(projected.CheckpointMinIntervalMs, Is.EqualTo(0));
			Assert.That(projected.UserAgent, Is.EqualTo(string.Empty));
			Assert.That(projected.ChecksumType, Is.EqualTo(EChecksumType.None));
		}

		[TestCase("ChunkSizeBytes", EngineSettings.MinChunkSizeBytes - 1)]
		[TestCase("ChunkSizeBytes", EngineSettings.MaxChunkSizeBytes + 1)]
		[TestCase("MaxChannels", EngineSettings.MinMaxChannels - 1)]
		[TestCase("MaxChannels", EngineSettings.MaxMaxChannels + 1)]
		[TestCase("IoBufferSize", EngineSettings.MinIoBufferSize - 1)]
		[TestCase("IoBufferSize", EngineSettings.MaxIoBufferSize + 1)]
		[TestCase("MaxChunkRetries", -1)]
		[TestCase("MaxChunkRetries", EngineSettings.MaxMaxChunkRetries + 1)]
		[TestCase("MaxRetryDelayMs", -1)]
		[TestCase("MaxRetryDelayMs", EngineSettings.MaxMaxRetryDelayMs + 1)]
		[TestCase("ConnectTimeoutMs", EngineSettings.MinConnectTimeoutMs - 1)]
		[TestCase("ConnectTimeoutMs", EngineSettings.MaxConnectTimeoutMs + 1)]
		[TestCase("CheckpointMinIntervalMs", -1)]
		[TestCase("CheckpointMinIntervalMs", EngineSettings.MaxCheckpointMinIntervalMs + 1)]
		public void OutOfRangeValues_AreReportedByFieldName(string field, int value)
		{
			EngineSettings settings = EngineSettings.FromEngineDefaults();

			switch (field)
			{
				case "ChunkSizeBytes": settings.ChunkSizeBytes = value; break;
				case "MaxChannels": settings.MaxChannels = value; break;
				case "IoBufferSize": settings.IoBufferSize = value; break;
				case "MaxChunkRetries": settings.MaxChunkRetries = value; break;
				case "MaxRetryDelayMs": settings.MaxRetryDelayMs = value; break;
				case "ConnectTimeoutMs": settings.ConnectTimeoutMs = value; break;
				case "CheckpointMinIntervalMs": settings.CheckpointMinIntervalMs = value; break;
			}

			IReadOnlyList<string> errors = settings.Validate();

			Assert.That(errors, Is.Not.Empty);
			Assert.That(errors.Any(e => e.Contains(field, StringComparison.Ordinal)), Is.True,
				"expected an error naming " + field + "; got: " + string.Join(" | ", errors));

			Assert.Throws<InvalidOperationException>(() => settings.ToFileTransferSettings());
		}

		[Test]
		public void BoundaryValues_AreAccepted()
		{
			EngineSettings settings = EngineSettings.FromEngineDefaults();

			settings.ChunkSizeBytes = EngineSettings.MinChunkSizeBytes;
			settings.MaxChannels = EngineSettings.MaxMaxChannels;
			settings.IoBufferSize = EngineSettings.MaxIoBufferSize;
			settings.MaxChunkRetries = 0;
			settings.MaxRetryDelayMs = 0;
			settings.ConnectTimeoutMs = EngineSettings.MaxConnectTimeoutMs;
			settings.CheckpointMinIntervalMs = 0;

			Assert.That(settings.Validate(), Is.Empty);
		}

		[Test]
		public void OversizedChunkAboveEngineCeiling_IsRejected()
		{
			EngineSettings settings = EngineSettings.FromEngineDefaults();

			settings.ChunkSizeBytes = EngineSettings.MaxChunkSizeBytes + 1;

			Assert.That(settings.Validate(), Has.Some.Contains("ChunkSizeBytes"));
		}

		[TestCase("has\ttab")]
		[TestCase("has\nnewline")]
		[TestCase("has\r carriage return")]
		[TestCase("has \u007f del")]
		public void UserAgentWithControlCharacters_IsRejected(string userAgent)
		{
			EngineSettings settings = EngineSettings.FromEngineDefaults();

			settings.UserAgent = userAgent;

			Assert.That(settings.Validate(), Has.Some.Contains("UserAgent"));
		}

		[Test]
		public void OverlongUserAgent_IsRejected()
		{
			EngineSettings settings = EngineSettings.FromEngineDefaults();

			settings.UserAgent = new string('A', EngineSettings.MaxUserAgentLength + 1);

			Assert.That(settings.Validate(), Has.Some.Contains("UserAgent"));
		}

		[TestCase("")]
		[TestCase("BeaverDamLoader/0.1 (compatible; downloads only)")]
		public void AcceptableUserAgents_IsValid(string userAgent)
		{
			EngineSettings settings = EngineSettings.FromEngineDefaults();

			settings.UserAgent = userAgent;

			Assert.That(settings.Validate(), Is.Empty);
		}

		[Test]
		public void Clone_IsIndependent()
		{
			EngineSettings original = EngineSettings.FromEngineDefaults();

			EngineSettings copy = original.Clone();

			copy.MaxChannels = 64;

			Assert.That(original.MaxChannels, Is.Not.EqualTo(64));
		}

		[Test]
		public void AppSettings_ExposeEngineValidationAndDefaultToEngineValues()
		{
			AppSettings settings = AppSettings.CreateDefault();

			Assert.That(settings.Validate(), Is.Empty);
			Assert.That(
				settings.Engine.ChunkSizeBytes,
				Is.EqualTo(new FileTransferSettings().ChunkSizeBytes));
		}

		[Test]
		public void AppSettings_Clone_IsIndependentForTheEngineBlock()
		{
			AppSettings original = AppSettings.CreateDefault();

			AppSettings copy = original.Clone();

			copy.Engine.MaxChannels = 1;

			Assert.That(original.Engine.MaxChannels, Is.Not.EqualTo(1));
		}
	}
}
