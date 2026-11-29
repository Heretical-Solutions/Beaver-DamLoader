using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using HereticalSolutions.BeaverDamLoader.Models;
using HereticalSolutions.BeaverDamLoader.Services;

using HereticalSolutions.Networking.FileTransfer;

namespace HereticalSolutions.BeaverDamLoader.Controls
{
	/// <summary>
	/// One visible cell of the cube map: the chunks it stands for and the byte range they cover.
	/// </summary>
	/// <remarks>
	/// Deliberately free of any Avalonia type, so the aggregation rules are unit-testable without
	/// touching the UI thread and without initialising the rendering control.
	/// </remarks>
	public sealed class ChunkBucket
	{
		/// <summary>Zero-based bucket index.</summary>
		public int Index { get; init; }

		/// <summary>First chunk index the bucket represents.</summary>
		public int FirstChunk { get; init; }

		/// <summary>One past the last chunk index the bucket represents.</summary>
		public int LastChunkExclusive { get; init; }

		/// <summary>Inclusive first byte offset.</summary>
		public long StartByte { get; init; }

		/// <summary>Inclusive last byte offset, or -1 when the size is unknown.</summary>
		public long EndByte { get; init; } = -1;

		/// <summary>Representative state, chosen by the approved priority order.</summary>
		public EChunkState State { get; init; }

		/// <summary>Per-state counts inside this bucket, so aggregation never hides the mix.</summary>
		public IReadOnlyDictionary<EChunkState, int> Counts { get; init; } =
			ChunkMapProjection.EmptyCounts;

		/// <summary>How many chunks the bucket aggregates.</summary>
		public int ChunkCount => LastChunkExclusive - FirstChunk;

		/// <summary>True when more than one chunk is folded into this cell.</summary>
		public bool IsAggregate => ChunkCount > 1;

		/// <summary>Hover and focus text: index, byte interval, state and aggregated counts.</summary>
		public string Description
		{
			get
			{
				string range = EndByte >= 0
					? "bytes " + Number(StartByte) + "–" + Number(EndByte)
					: "byte range unknown";

				string scope = IsAggregate
					? "chunks " + Number(FirstChunk) + "–" + Number(LastChunkExclusive - 1) +
						" (" + Number(ChunkCount) + " aggregated)"
					: "chunk " + Number(FirstChunk);

				return "Cube " + Number(Index) + " · " + scope + " · " + range + " · " +
					StateLabel(State) + (IsAggregate ? " (aggregated)" : string.Empty) +
					" · " + StateCountsText(Counts);
			}
		}

		/// <summary>Text for one state.</summary>
		public static string StateLabel(EChunkState state)
		{
			return state switch
			{
				EChunkState.Pending => "pending",
				EChunkState.InFlight => "in flight",
				EChunkState.Written => "written",
				EChunkState.Failed => "failed",
				_ => "cancelled"
			};
		}

		/// <summary>Exact per-state counts as text.</summary>
		public static string StateCountsText(IReadOnlyDictionary<EChunkState, int> counts)
		{
			var parts = new List<string>(5);

			foreach (EChunkState state in Priority)
			{
				counts.TryGetValue(state, out int value);

				parts.Add(StateLabel(state) + " " + Number(value));
			}

			return string.Join(" · ", parts);
		}

		/// <summary>The approved aggregation priority, highest first.</summary>
		public static readonly EChunkState[] Priority =
		{
			EChunkState.Failed,
			EChunkState.InFlight,
			EChunkState.Cancelled,
			EChunkState.Pending,
			EChunkState.Written
		};

		private static string Number(long value)
		{
			return value.ToString("N0", CultureInfo.InvariantCulture);
		}
	}

	/// <summary>
	/// The pure geometry and aggregation rules behind the cube map: which chunks fold into which
	/// visible cell, which state a folded cell shows, and the semantic colour role for each state.
	/// </summary>
	/// <remarks>
	/// This type has no Avalonia dependency on purpose. The drawing control is a
	/// <c>Control</c> subclass whose static initialiser latches the UI dispatcher to whichever
	/// thread first touches it, so keeping the testable aggregation logic here lets the unit tests
	/// exercise the rules on any thread without corrupting the headless UI session's affinity.
	/// </remarks>
	public static class ChunkCubeLayout
	{
		/// <summary>Approved design target for visible cells.</summary>
		public const int MaxVisibleCells = 1024;

		/// <summary>Gap between cubes in device-independent pixels.</summary>
		public const double CubeGap = 1.0;

		/// <summary>Theme resource for the pending role.</summary>
		public const string PendingResourceKey = "DamLoaderChunkPendingBrush";

		/// <summary>Theme resource for the in-flight role.</summary>
		public const string InFlightResourceKey = "DamLoaderChunkInFlightBrush";

		/// <summary>Theme resource for the written role.</summary>
		public const string WrittenResourceKey = "DamLoaderChunkWrittenBrush";

		/// <summary>Theme resource for the failed role.</summary>
		public const string FailedResourceKey = "DamLoaderChunkFailedBrush";

		/// <summary>Theme resource for the cancelled role.</summary>
		public const string CancelledResourceKey = "DamLoaderChunkCancelledBrush";

		/// <summary>Builds the visible buckets for a projection.</summary>
		public static IReadOnlyList<ChunkBucket> BuildBuckets(ChunkMapProjection projection)
		{
			IReadOnlyList<EChunkState> states = projection.States;

			int count = states.Count;

			if (count == 0)
				return Array.Empty<ChunkBucket>();

			// Spend the whole visible budget: chunks are spread as evenly as possible over
			// min(count, 1024) cells, so the first (count mod cells) cells carry one extra chunk.
			// A uniform-span scheme would waste the budget, collapsing 1025 chunks into 513 cells.
			int cellCount = Math.Min(count, MaxVisibleCells);

			int baseSpan = count / cellCount;

			int remainder = count % cellCount;

			var result = new List<ChunkBucket>(cellCount);

			long chunkSize = projection.ChunkSizeBytes;

			long total = projection.TotalBytes;

			int cursor = 0;

			for (int cell = 0; cell < cellCount; cell++)
			{
				int span = baseSpan + (cell < remainder ? 1 : 0);

				int first = cursor;

				int lastExclusive = first + span;

				cursor = lastExclusive;

				var counts = new Dictionary<EChunkState, int>
				{
					{ EChunkState.Pending, 0 },
					{ EChunkState.InFlight, 0 },
					{ EChunkState.Written, 0 },
					{ EChunkState.Failed, 0 },
					{ EChunkState.Cancelled, 0 }
				};

				for (int i = first; i < lastExclusive; i++)
					counts[states[i]]++;

				EChunkState representative = RepresentativeState(counts);

				long startByte = chunkSize > 0 ? first * chunkSize : -1;

				long endByte = chunkSize > 0
					? (lastExclusive * chunkSize) - 1
					: -1;

				if (endByte >= 0 && total > 0 && endByte > total - 1)
					endByte = total - 1;

				result.Add(new ChunkBucket
				{
					Index = cell,
					FirstChunk = first,
					LastChunkExclusive = lastExclusive,
					StartByte = startByte,
					EndByte = endByte,
					State = representative,
					Counts = counts
				});
			}

			return result;
		}

		/// <summary>Picks the highest-priority state present in a bucket.</summary>
		public static EChunkState RepresentativeState(
			IReadOnlyDictionary<EChunkState, int> counts)
		{
			foreach (EChunkState state in ChunkBucket.Priority)
			{
				if (counts.TryGetValue(state, out int value) && value > 0)
					return state;
			}

			return EChunkState.Written;
		}

		/// <summary>Theme resource key for a state.</summary>
		public static string ResourceKeyFor(EChunkState state)
		{
			return state switch
			{
				EChunkState.Pending => PendingResourceKey,
				EChunkState.InFlight => InFlightResourceKey,
				EChunkState.Written => WrittenResourceKey,
				EChunkState.Failed => FailedResourceKey,
				_ => CancelledResourceKey
			};
		}

		/// <summary>
		/// Chooses a cell size that lays the map out as roughly a square block of cubes, never a
		/// single long ribbon, and never larger than a cube needs to be to read as one.
		/// </summary>
		public static double CellSize(int cellCount, double width, bool isStrip)
		{
			if (cellCount == 0 || width <= 0)
				return 0d;

			// The widest a cube ever needs to be to read as a cube.
			const double PreferredCell = 10d;

			if (isStrip)
			{
				// One row: every bucket gets an equal share of the width, floored so a very
				// large map still shows distinguishable cells.
				double shared = (width - ((cellCount - 1) * CubeGap)) / cellCount;

				return Math.Max(1.5d, Math.Min(PreferredCell, shared));
			}

			int preferredColumns = (int)Math.Ceiling(Math.Sqrt(cellCount));

			double widestUsable = (width - ((preferredColumns - 1) * CubeGap)) / Math.Max(1, preferredColumns);

			double size = Math.Min(PreferredCell, widestUsable);

			return Math.Max(2d, size);
		}

		/// <summary>Column count for a cell size, honouring the single-row strip mode.</summary>
		public static int Columns(int cellCount, double width, double cell, bool isStrip)
		{
			if (isStrip)
				return Math.Max(1, cellCount);

			if (width <= 0 || cell <= 0)
				return 1;

			return Math.Max(1, (int)Math.Floor((width + CubeGap) / (cell + CubeGap)));
		}

		/// <summary>Aggregation note in words, so folded cells are never colour-only.</summary>
		public static string DescribeAggregation(IReadOnlyList<ChunkBucket> buckets, int chunkCount)
		{
			if (buckets.Count == 0)
				return "No chunks.";

			if (buckets.Count == chunkCount)
				return chunkCount.ToString("N0", CultureInfo.InvariantCulture) + " chunks, one cube each.";

			return chunkCount.ToString("N0", CultureInfo.InvariantCulture) + " chunks shown as " +
				buckets.Count.ToString("N0", CultureInfo.InvariantCulture) +
				" cubes: consecutive chunks are aggregated, and each cube reports its own " +
				"range and per-state counts.";
		}

		/// <summary>Exact per-state totals across a set of buckets.</summary>
		public static IReadOnlyDictionary<EChunkState, int> TotalCounts(
			IReadOnlyList<ChunkBucket> buckets)
		{
			var totals = new Dictionary<EChunkState, int>
			{
				{ EChunkState.Pending, 0 },
				{ EChunkState.InFlight, 0 },
				{ EChunkState.Written, 0 },
				{ EChunkState.Failed, 0 },
				{ EChunkState.Cancelled, 0 }
			};

			foreach (ChunkBucket bucket in buckets)
			{
				foreach (KeyValuePair<EChunkState, int> pair in bucket.Counts)
					totals[pair.Key] += pair.Value;
			}

			return totals;
		}
	}
}
