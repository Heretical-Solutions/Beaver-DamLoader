using System;
using System.Collections.Generic;
using System.Linq;

using HereticalSolutions.BeaverDamLoader.Controls;
using HereticalSolutions.BeaverDamLoader.Models;
using HereticalSolutions.BeaverDamLoader.Services;
using HereticalSolutions.BeaverDamLoader.Tests.Support;

using HereticalSolutions.Networking.FileTransfer;

using NUnit.Framework;

namespace HereticalSolutions.BeaverDamLoader.Tests.Controls
{
	/// <summary>
	/// Pure chunk-map logic tests (spec 10): aggregation boundaries, the exact state priority,
	/// per-state counts, byte ranges, and the offline/stream/completed/empty projections. Anything
	/// needing a live Avalonia application — palette resolution, geometry, hover and focus —
	/// lives in the headless UI suite.
	/// </summary>
	[TestFixture]
	[Category("Unit")]
	public sealed class ChunkCubeBucketingTests
	{
		private const long Total = 4 * 1024 * 1024;

		private const int Chunk = 1024 * 1024;

		// ------------------------------------------------------------------
		// Semantic role keys
		// ------------------------------------------------------------------

		[TestCase(EChunkState.Pending, "DamLoaderChunkPendingBrush")]
		[TestCase(EChunkState.InFlight, "DamLoaderChunkInFlightBrush")]
		[TestCase(EChunkState.Written, "DamLoaderChunkWrittenBrush")]
		[TestCase(EChunkState.Failed, "DamLoaderChunkFailedBrush")]
		[TestCase(EChunkState.Cancelled, "DamLoaderChunkCancelledBrush")]
		public void EveryState_MapsToItsOwnSemanticResourceKey(EChunkState state, string expectedKey)
		{
			Assert.That(ChunkCubeLayout.ResourceKeyFor(state), Is.EqualTo(expectedKey));
		}

		[Test]
		public void TheFiveStates_MapToFiveDistinctKeys()
		{
			string[] keys = Enum.GetValues<EChunkState>()
				.Select(ChunkCubeLayout.ResourceKeyFor)
				.Distinct()
				.ToArray();

			Assert.That(keys, Has.Length.EqualTo(5));
		}

		// ------------------------------------------------------------------
		// Bucketing and aggregation boundaries
		// ------------------------------------------------------------------

		[Test]
		public void SmallMap_DrawsOneCubePerChunkWithNoAggregation()
		{
			var states = new[]
			{
				EChunkState.Written,
				EChunkState.InFlight,
				EChunkState.Pending,
				EChunkState.Pending
			};

			IReadOnlyList<ChunkBucket> buckets = ChunkCubeLayout.BuildBuckets(Live(states));

			Assert.That(buckets, Has.Count.EqualTo(4));

			for (int i = 0; i < 4; i++)
			{
				Assert.That(buckets[i].Index, Is.EqualTo(i));
				Assert.That(buckets[i].ChunkCount, Is.EqualTo(1));
				Assert.That(buckets[i].IsAggregate, Is.False);
				Assert.That(buckets[i].State, Is.EqualTo(states[i]));
			}
		}

		[Test]
		public void ExactlyTheDesignTarget_IsNotAggregated()
		{
			IReadOnlyList<ChunkBucket> buckets = ChunkCubeLayout.BuildBuckets(
				Live(Enumerable.Repeat(EChunkState.Written, ChunkCubeLayout.MaxVisibleCells).ToArray()));

			Assert.That(buckets, Has.Count.EqualTo(1024));
			Assert.That(buckets.All(b => !b.IsAggregate), Is.True);
		}

		[Test]
		public void OnePastTheDesignTarget_AggregatesIntoTheTargetCellCount()
		{
			IReadOnlyList<ChunkBucket> buckets = ChunkCubeLayout.BuildBuckets(
				Live(Enumerable.Repeat(EChunkState.Written, ChunkCubeLayout.MaxVisibleCells + 1).ToArray()));

			Assert.That(buckets, Has.Count.EqualTo(1024), "the map is bounded to 1024 visible cells");
			Assert.That(buckets.Sum(b => b.ChunkCount), Is.EqualTo(1025), "no chunk is lost");
			Assert.That(buckets[0].ChunkCount, Is.EqualTo(2), "the remainder lands in the first cells");
			Assert.That(buckets[0].IsAggregate, Is.True);
			Assert.That(buckets[1].ChunkCount, Is.EqualTo(1));
			Assert.That(buckets.Last().ChunkCount, Is.EqualTo(1));
		}

		[Test]
		public void HugeMap_StaysBoundedAndKeepsEveryChunkAccounted()
		{
			IReadOnlyList<ChunkBucket> buckets = ChunkCubeLayout.BuildBuckets(
				Live(Enumerable.Repeat(EChunkState.Pending, 100_000).ToArray()));

			Assert.That(buckets, Has.Count.EqualTo(1024));
			Assert.That(buckets.Sum(b => b.ChunkCount), Is.EqualTo(100_000));
			Assert.That(buckets.Last().LastChunkExclusive, Is.EqualTo(100_000));
		}

		[Test]
		public void Buckets_CoverContiguousChunkIndexesWithoutGaps()
		{
			IReadOnlyList<ChunkBucket> buckets = ChunkCubeLayout.BuildBuckets(
				Live(Enumerable.Repeat(EChunkState.Pending, 4_096).ToArray()));

			int expected = 0;

			foreach (ChunkBucket bucket in buckets)
			{
				Assert.That(bucket.FirstChunk, Is.EqualTo(expected), "bucket " + bucket.Index);
				Assert.That(bucket.LastChunkExclusive - bucket.FirstChunk, Is.EqualTo(bucket.ChunkCount));

				expected = bucket.LastChunkExclusive;
			}

			Assert.That(expected, Is.EqualTo(4_096));
		}

		[Test]
		public void Buckets_CoverContiguousByteRangesAcrossTheWholePayload()
		{
			IReadOnlyList<ChunkBucket> buckets = ChunkCubeLayout.BuildBuckets(
				Live(Enumerable.Repeat(EChunkState.Pending, 4_096).ToArray(), totalBytes: 4_096L * Chunk));

			Assert.That(buckets[0].StartByte, Is.Zero);

			for (int i = 1; i < buckets.Count; i++)
				Assert.That(buckets[i].StartByte, Is.EqualTo(buckets[i - 1].EndByte + 1), "bucket " + i);

			Assert.That(buckets.Last().EndByte, Is.EqualTo(4_096L * Chunk - 1));
		}

		[Test]
		public void UnknownSize_StillBucketsChunksButReportsTheRangeAsUnknown()
		{
			IReadOnlyList<ChunkBucket> buckets = ChunkCubeLayout.BuildBuckets(
				Live(
					Enumerable.Repeat(EChunkState.InFlight, 2_048).ToArray(),
					totalBytes: -1,
					chunkSize: -1));

			Assert.That(buckets, Has.Count.EqualTo(1024));
			Assert.That(buckets.All(b => b.StartByte < 0 && b.EndByte < 0), Is.True);
			Assert.That(buckets[0].Description, Does.Contain("byte range unknown"));
		}

		// ------------------------------------------------------------------
		// The approved aggregation priority
		// ------------------------------------------------------------------

		[TestCase(new[] { EChunkState.Written }, EChunkState.Written)]
		[TestCase(new[] { EChunkState.Pending, EChunkState.Written }, EChunkState.Pending)]
		[TestCase(new[] { EChunkState.Cancelled, EChunkState.Pending, EChunkState.Written }, EChunkState.Cancelled)]
		[TestCase(new[] { EChunkState.InFlight, EChunkState.Cancelled, EChunkState.Pending, EChunkState.Written }, EChunkState.InFlight)]
		[TestCase(new[] { EChunkState.Failed, EChunkState.InFlight, EChunkState.Cancelled, EChunkState.Pending, EChunkState.Written }, EChunkState.Failed)]
		[TestCase(new[] { EChunkState.Written, EChunkState.Failed }, EChunkState.Failed)]
		[TestCase(new[] { EChunkState.InFlight, EChunkState.Failed }, EChunkState.Failed)]
		[TestCase(new[] { EChunkState.Cancelled, EChunkState.InFlight }, EChunkState.InFlight)]
		[TestCase(new[] { EChunkState.Pending, EChunkState.Cancelled }, EChunkState.Cancelled)]
		public void AggregateCell_TakesTheHighestPriorityStatePresent(
			EChunkState[] members,
			EChunkState expected)
		{
			var counts = new Dictionary<EChunkState, int>();

			foreach (EChunkState state in members)
			{
				counts.TryGetValue(state, out int value);

				counts[state] = value + 1;
			}

			Assert.That(ChunkCubeLayout.RepresentativeState(counts), Is.EqualTo(expected));
		}

		[Test]
		public void AggregateCell_PriorityOrderIsExactlyAsApproved()
		{
			Assert.That(ChunkBucket.Priority, Is.EqualTo(new[]
			{
				EChunkState.Failed,
				EChunkState.InFlight,
				EChunkState.Cancelled,
				EChunkState.Pending,
				EChunkState.Written
			}));
		}

		[Test]
		public void AggregateCell_PriorityHoldsAcrossARealMixedMap()
		{
			var states = new EChunkState[2048];

			for (int i = 0; i < 1024; i++)
				states[i] = i == 500 ? EChunkState.Failed : EChunkState.Written;

			for (int i = 1024; i < 2048; i++)
				states[i] = EChunkState.Pending;

			IReadOnlyList<ChunkBucket> buckets = ChunkCubeLayout.BuildBuckets(Live(states));

			Assert.That(buckets, Has.Count.EqualTo(1024));
			Assert.That(buckets.Sum(b => b.ChunkCount), Is.EqualTo(2048));
			Assert.That(buckets[0].State, Is.EqualTo(EChunkState.Written), "chunks 0 and 1 are both written");
			Assert.That(buckets[250].State, Is.EqualTo(EChunkState.Failed), "chunk 500 is the failure");
			Assert.That(buckets[1023].State, Is.EqualTo(EChunkState.Pending));
		}

		[Test]
		public void AggregateCell_KeepsExactPerStateCountsSoNothingIsHidden()
		{
			var states = new EChunkState[2048];

			for (int i = 0; i < 2048; i++)
				states[i] = i < 300
					? EChunkState.Failed
					: (i < 700 ? EChunkState.InFlight : EChunkState.Written);

			IReadOnlyList<ChunkBucket> buckets = ChunkCubeLayout.BuildBuckets(Live(states));

			Assert.That(buckets[0].ChunkCount, Is.EqualTo(2));

			var totals = new Dictionary<EChunkState, int>();

			foreach (ChunkBucket bucket in buckets)
			{
				foreach (KeyValuePair<EChunkState, int> pair in bucket.Counts)
				{
					totals.TryGetValue(pair.Key, out int value);

					totals[pair.Key] = value + pair.Value;
				}
			}

			Assert.That(totals[EChunkState.Failed], Is.EqualTo(300));
			Assert.That(totals[EChunkState.InFlight], Is.EqualTo(400));
			Assert.That(totals[EChunkState.Written], Is.EqualTo(1348));
			Assert.That(totals.Values.Sum(), Is.EqualTo(2048));
		}

		[Test]
		public void AggregateDescription_StatesIndexRangeCountsAndThatItIsAggregated()
		{
			var states = new EChunkState[2048];

			for (int i = 0; i < 2048; i++)
				states[i] = i % 2 == 0 ? EChunkState.Written : EChunkState.Pending;

			ChunkBucket bucket = ChunkCubeLayout.BuildBuckets(
				Live(states, totalBytes: 2048L * Chunk))[0];

			string text = bucket.Description;

			Assert.That(text, Does.Contain("Cube 0"));
			Assert.That(text, Does.Contain("chunks 0–1"));
			Assert.That(text, Does.Contain("(2 aggregated)"));
			Assert.That(text, Does.Contain("bytes 0–2,097,151"));
			Assert.That(text, Does.Contain("written 1"));
			Assert.That(text, Does.Contain("pending 1"));
		}

		[Test]
		public void SingleCellDescription_DoesNotClaimAggregation()
		{
			ChunkBucket bucket = ChunkCubeLayout.BuildBuckets(
				Live(new[] { EChunkState.InFlight }, totalBytes: Chunk))[0];

			Assert.That(bucket.Description, Does.Contain("chunk 0"));
			Assert.That(bucket.Description, Does.Not.Contain("aggregated"));
			Assert.That(bucket.Description, Does.Contain("in flight"));
			Assert.That(bucket.Description, Does.Contain("bytes 0–1,048,575"));
		}

		// ------------------------------------------------------------------
		// Offline, stream, completed and empty projections
		// ------------------------------------------------------------------

		[Test]
		public void OfflineCheckpoint_YieldsOnlyWrittenAndPending()
		{
			TransferCheckpoint checkpoint = Inspections.KnownSizeCheckpoint(
				"/artifacts/payload.bin", Total, Chunk, writtenChunks: 2);

			ArtifactInspection inspection = Inspections.FromCheckpoint(checkpoint, true, Total);

			var entry = new CatalogEntry(Records.Interrupted("/artifacts/payload.bin"), null, inspection);

			ChunkMapProjection projection = ChunkMapProjector.Project(entry);

			Assert.That(projection.Source, Is.EqualTo(EChunkMapSource.OfflineCheckpoint));
			Assert.That(projection.States, Has.Count.EqualTo(4));
			Assert.That(projection.States, Is.All.Matches<EChunkState>(
				state => state == EChunkState.Written || state == EChunkState.Pending));
			Assert.That(projection.Counts[EChunkState.InFlight], Is.Zero);
			Assert.That(projection.Counts[EChunkState.Failed], Is.Zero);
			Assert.That(projection.Counts[EChunkState.Cancelled], Is.Zero);
			Assert.That(projection.IsLive, Is.False);
			Assert.That(projection.IsOfflineCheckpointMap(), Is.True);
		}

		[Test]
		public void LiveSnapshot_ExposesAllFiveStates()
		{
			var states = new[]
			{
				EChunkState.Written,
				EChunkState.InFlight,
				EChunkState.Pending,
				EChunkState.Failed,
				EChunkState.Cancelled
			};

			ChunkMapProjection projection = Live(states);

			Assert.That(projection.IsLive, Is.True);

			foreach (EChunkState state in states)
				Assert.That(projection.Counts[state], Is.EqualTo(1));
		}

		[Test]
		public void StreamMode_HasNoChunkMapAtAll()
		{
			var snapshot = new TransferSnapshot(
				"job-1",
				"https://example.test/payload.bin",
				"/artifacts/payload.bin",
				ETransferStatus.Downloading,
				EAcquisitionMode.Stream,
				-1,
				1024,
				-1f,
				0,
				0,
				0,
				Array.Empty<EChunkState>(),
				false,
				null);

			var entry = new CatalogEntry(Records.Stream("/artifacts/payload.bin"), snapshot, null);

			ChunkMapProjection projection = ChunkMapProjector.Project(entry);

			Assert.That(projection.IsSequential, Is.True);
			Assert.That(projection.States, Is.Empty);
			Assert.That(projection.Explanation, Does.Contain("sequential"));
			Assert.That(ChunkCubeLayout.BuildBuckets(projection), Is.Empty);
		}

		[Test]
		public void OfflineStreamRecord_IsAlsoSequential()
		{
			var entry = new CatalogEntry(
				Records.Stream("/artifacts/payload.bin"),
				null,
				Inspections.StreamArtifact(1024));

			ChunkMapProjection projection = ChunkMapProjector.Project(entry);

			Assert.That(projection.IsSequential, Is.True);
			Assert.That(projection.States, Is.Empty);
		}

		[Test]
		public void CompletedRecord_StatesTheCheckpointRetired_RatherThanFakingAnAllWrittenMap()
		{
			DownloadRecord record = Records.Completed("/artifacts/payload.bin");

			record.ArtifactDisposition = EArtifactDisposition.CheckpointRetiredOnCompletion;

			var entry = new CatalogEntry(record, null, Inspections.NothingOnDisk());

			ChunkMapProjection projection = ChunkMapProjector.Project(entry);

			Assert.That(projection.Source, Is.EqualTo(EChunkMapSource.None));
			Assert.That(projection.States, Is.Empty);
			Assert.That(projection.Explanation, Does.Contain("retired"));
		}

		[Test]
		public void UnreadableCheckpoint_ReportsNoMapAndSaysWhy()
		{
			var entry = new CatalogEntry(
				Records.Failed("/artifacts/payload.bin"),
				null,
				Inspections.UnreadableCheckpoint(destinationExists: true, destinationLength: 1024));

			ChunkMapProjection projection = ChunkMapProjector.Project(entry);

			Assert.That(projection.Source, Is.EqualTo(EChunkMapSource.None));
			Assert.That(projection.States, Is.Empty);
			Assert.That(projection.Explanation, Does.Contain("could not be read"));
		}

		[Test]
		public void EmptyAndNullMaps_ProduceNoCellsButStillExplainThemselves()
		{
			Assert.That(ChunkCubeLayout.BuildBuckets(new ChunkMapProjection()), Is.Empty);
			Assert.That(ChunkCubeLayout.BuildBuckets(Live(Array.Empty<EChunkState>())), Is.Empty);
		}

		[Test]
		public void ExactList_ProjectsOneRowPerChunkEvenWhenTheGridAggregates()
		{
			var states = new EChunkState[4_096];

			for (int i = 0; i < states.Length; i++)
				states[i] = i < 2_000 ? EChunkState.Written : EChunkState.Pending;

			ChunkMapProjection projection = Live(
				states,
				totalBytes: 4_096L * 1024,
				chunkSize: 1024);

			Assert.That(ChunkCubeLayout.BuildBuckets(projection), Has.Count.EqualTo(1024));

			IReadOnlyList<ChunkDetail> exact = ChunkDetailProjector.Project(projection);

			Assert.That(exact, Has.Count.EqualTo(4_096), "aggregation must not hide a chunk");
			Assert.That(exact[0].Index, Is.Zero);
			Assert.That(exact[0].StartByte, Is.Zero);
			Assert.That(exact[0].EndByte, Is.EqualTo(1023));
			Assert.That(exact[0].Length, Is.EqualTo(1024));
			Assert.That(exact[0].StateText, Is.EqualTo("written"));
			Assert.That(exact[2_000].StateText, Is.EqualTo("pending"));
			Assert.That(exact[4_095].RangeText, Is.EqualTo("4,193,280 – 4,194,303"));
			Assert.That(exact.Last().EndByte, Is.EqualTo(4_096L * 1024 - 1));
		}

		[Test]
		public void ExactList_LastChunkIsClampedToThePayloadAndNeverOverrunsIt()
		{
			var projection = new ChunkMapProjection
			{
				Source = EChunkMapSource.LiveSnapshot,
				States = new[] { EChunkState.Written, EChunkState.Written, EChunkState.Pending },
				ChunkSizeBytes = 4,
				TotalBytes = 10
			};

			IReadOnlyList<ChunkDetail> exact = ChunkDetailProjector.Project(projection);

			Assert.That(exact[0].EndByte, Is.EqualTo(3));
			Assert.That(exact[2].StartByte, Is.EqualTo(8));
			Assert.That(exact[2].EndByte, Is.EqualTo(9));
			Assert.That(exact[2].Length, Is.EqualTo(2));
		}

		[Test]
		public void ExactList_UnknownSizeReportsUnknownRanges()
		{
			var projection = Live(
				new[] { EChunkState.InFlight, EChunkState.Pending },
				totalBytes: -1,
				chunkSize: -1);

			IReadOnlyList<ChunkDetail> exact = ChunkDetailProjector.Project(projection);

			Assert.That(exact[0].RangeText, Is.EqualTo("unknown"));
			Assert.That(exact[0].LengthText, Is.EqualTo("unknown"));
		}

		// ------------------------------------------------------------------
		// Helpers
		// ------------------------------------------------------------------

		private static ChunkMapProjection Live(
			EChunkState[] states,
			long totalBytes = Total,
			long? chunkSize = Chunk)
		{
			return new ChunkMapProjection
			{
				Source = EChunkMapSource.LiveSnapshot,
				States = states,
				Counts = ChunkMapProjector.Count(states),
				ChunkSizeBytes = chunkSize ?? (states.Length > 0 && totalBytes > 0
					? (long)Math.Ceiling(totalBytes / (double)states.Length)
					: -1),
				TotalBytes = totalBytes
			};
		}
	}

	internal static class ChunkMapProjectionExtensions
	{
		public static bool IsOfflineCheckpointMap(this ChunkMapProjection projection)
		{
			return projection.Source == EChunkMapSource.OfflineCheckpoint;
		}
	}
}
