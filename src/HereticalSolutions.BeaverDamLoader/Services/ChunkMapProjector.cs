using System;
using System.Collections.Generic;

using HereticalSolutions.BeaverDamLoader.Models;

using HereticalSolutions.Networking.FileTransfer;

namespace HereticalSolutions.BeaverDamLoader.Services
{
	/// <summary>Where a chunk map came from.</summary>
	public enum EChunkMapSource
	{
		/// <summary>No map: nothing to show, or a completed transfer whose checkpoint retired.</summary>
		None,

		/// <summary>A live immutable engine snapshot. All five states are meaningful.</summary>
		LiveSnapshot,

		/// <summary>An offline checkpoint. Only Written and Pending exist.</summary>
		OfflineCheckpoint,

		/// <summary>A stream-mode transfer: sequential, with no chunk map at all.</summary>
		SequentialStream
	}

	/// <summary>
	/// The chunk states to visualize, with the provenance that decides which states may appear.
	/// Offline maps never invent in-flight states (spec 7.1, design 7.3).
	/// </summary>
	public sealed class ChunkMapProjection
	{
		/// <summary>Where the map came from.</summary>
		public EChunkMapSource Source { get; init; }

		/// <summary>The states, in chunk order. Empty when there is no map.</summary>
		public IReadOnlyList<EChunkState> States { get; init; } = Array.Empty<EChunkState>();

		/// <summary>Per-state counts over <see cref="States"/>.</summary>
		public IReadOnlyDictionary<EChunkState, int> Counts { get; init; } = EmptyCounts;

		/// <summary>Chunk size in bytes, when derivable.</summary>
		public long ChunkSizeBytes { get; init; } = -1;

		/// <summary>Total payload size, or -1 when unknown.</summary>
		public long TotalBytes { get; init; } = -1;

		/// <summary>Explicit message for the empty, stream and completed cases.</summary>
		public string Explanation { get; init; } = string.Empty;

		/// <summary>True when the map describes a sequential, non-chunked transfer.</summary>
		public bool IsSequential => Source == EChunkMapSource.SequentialStream;

		/// <summary>True when no cube can be drawn.</summary>
		public bool IsEmpty => States.Count == 0;

		/// <summary>True when the states came from a live runner.</summary>
		public bool IsLive => Source == EChunkMapSource.LiveSnapshot;

		/// <summary>Counts for every state, zero-filled.</summary>
		public static readonly IReadOnlyDictionary<EChunkState, int> EmptyCounts =
			new Dictionary<EChunkState, int>
			{
				{ EChunkState.Pending, 0 },
				{ EChunkState.InFlight, 0 },
				{ EChunkState.Written, 0 },
				{ EChunkState.Failed, 0 },
				{ EChunkState.Cancelled, 0 }
			};
	}

	/// <summary>
	/// Projects a catalog row into the chunk states the inspector must draw, using only real
	/// evidence: an immutable live snapshot, or a checkpoint's written flags.
	/// </summary>
	public static class ChunkMapProjector
	{
		/// <summary>Projects one row.</summary>
		public static ChunkMapProjection Project(CatalogEntry entry)
		{
			DownloadRecord record = entry.Record;

			TransferSnapshot? snapshot = entry.Snapshot;

			if (snapshot != null && snapshot.Mode == EAcquisitionMode.Stream)
			{
				return new ChunkMapProjection
				{
					Source = EChunkMapSource.SequentialStream,
					TotalBytes = snapshot.TotalBytes,
					Explanation = "Stream transfer: one sequential request, no chunk map."
				};
			}

			if (snapshot != null)
			{
				IReadOnlyList<EChunkState> states = snapshot.ChunkMap;

				return new ChunkMapProjection
				{
					Source = EChunkMapSource.LiveSnapshot,
					States = states,
					Counts = Count(states),
					ChunkSizeBytes = DeriveChunkSize(snapshot.TotalBytes, states.Count, record),
					TotalBytes = snapshot.TotalBytes,
					Explanation = states.Count == 0
						? "The transfer has not declared its chunk map yet."
						: string.Empty
				};
			}

			// Offline. A completed transfer retired its checkpoint, so there is nothing to draw
			// and nothing must be synthesized to look like an all-written map.
			if (record.LastKnownLifecycle == EDownloadLifecycle.Completed
				|| record.ArtifactDisposition == EArtifactDisposition.CheckpointRetiredOnCompletion)
			{
				return new ChunkMapProjection
				{
					Source = EChunkMapSource.None,
					TotalBytes = record.TotalBytes,
					Explanation = "Completed: the checkpoint was retired, so no chunk map is retained."
				};
			}

			if (record.LastKnownMode == EAcquisitionMode.Stream)
			{
				return new ChunkMapProjection
				{
					Source = EChunkMapSource.SequentialStream,
					TotalBytes = record.TotalBytes,
					Explanation = "Stream transfer: sequential and not resumable, so there is no chunk map."
				};
			}

			ArtifactInspection? inspection = entry.Inspection;

			if (inspection?.Checkpoint == null)
			{
				return new ChunkMapProjection
				{
					Source = EChunkMapSource.None,
					TotalBytes = record.TotalBytes,
					Explanation = inspection != null && inspection.CheckpointExists
						? "The checkpoint exists but could not be read, so no chunk map is available."
						: "No checkpoint is available for this download."
				};
			}

			TransferCheckpoint checkpoint = inspection.Checkpoint;

			var offline = new EChunkState[checkpoint.Chunks.Count];

			for (int i = 0; i < checkpoint.Chunks.Count; i++)
			{
				// A persisted checkpoint only ever records committed writes. Pending is the
				// complement; InFlight, Failed and Cancelled are live-only states.
				offline[i] = checkpoint.Chunks[i].Written ? EChunkState.Written : EChunkState.Pending;
			}

			return new ChunkMapProjection
			{
				Source = EChunkMapSource.OfflineCheckpoint,
				States = offline,
				Counts = Count(offline),
				ChunkSizeBytes = DeriveChunkSize(checkpoint.TotalBytes, offline.Length, record),
				TotalBytes = checkpoint.TotalBytes,
				Explanation = "Offline checkpoint: written ranges are durable, the remainder is pending."
			};
		}

		/// <summary>Counts each state over a map.</summary>
		public static IReadOnlyDictionary<EChunkState, int> Count(IReadOnlyList<EChunkState> states)
		{
			var counts = new Dictionary<EChunkState, int>
			{
				{ EChunkState.Pending, 0 },
				{ EChunkState.InFlight, 0 },
				{ EChunkState.Written, 0 },
				{ EChunkState.Failed, 0 },
				{ EChunkState.Cancelled, 0 }
			};

			for (int i = 0; i < states.Count; i++)
				counts[states[i]]++;

			return counts;
		}

		private static long DeriveChunkSize(long totalBytes, int chunkCount, DownloadRecord record)
		{
			if (chunkCount == 0)
				return -1;

			if (totalBytes > 0)
				return (long)Math.Ceiling((double)totalBytes / chunkCount);

			return record.TotalBytes > 0
				? (long)Math.Ceiling((double)record.TotalBytes / chunkCount)
				: -1;
		}
	}

	/// <summary>
	/// One exact chunk row for the virtualized list, so aggregation in the cube grid never
	/// prevents inspection of an individual chunk (design 7.3).
	/// </summary>
	public sealed class ChunkDetail
	{
		/// <summary>Zero-based chunk index.</summary>
		public int Index { get; init; }

		/// <summary>Inclusive first byte offset, or -1 when unknown.</summary>
		public long StartByte { get; init; }

		/// <summary>Inclusive last byte offset, or -1 when unknown.</summary>
		public long EndByte { get; init; }

		/// <summary>Chunk length in bytes, or -1 when unknown.</summary>
		public long Length { get; init; }

		/// <summary>The chunk's state.</summary>
		public EChunkState State { get; init; }

		/// <summary>Byte range as display text.</summary>
		public string RangeText => EndByte >= 0
			? StartByte.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " – " +
				EndByte.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)
			: "unknown";

		/// <summary>Length as display text.</summary>
		public string LengthText => Length >= 0
			? Length.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " bytes"
			: "unknown";

		/// <summary>State as display text.</summary>
		public string StateText => Controls.ChunkBucket.StateLabel(State);
	}

	/// <summary>Builds the exact chunk list for a projection.</summary>
	public static class ChunkDetailProjector
	{
		/// <summary>Projects every chunk individually, in order.</summary>
		public static System.Collections.Generic.IReadOnlyList<ChunkDetail> Project(ChunkMapProjection projection)
		{
			IReadOnlyList<EChunkState> states = projection.States;

			var rows = new System.Collections.Generic.List<ChunkDetail>(states.Count);

			long chunkSize = projection.ChunkSizeBytes;

			long total = projection.TotalBytes;

			for (int i = 0; i < states.Count; i++)
			{
				long start = chunkSize > 0 ? i * chunkSize : -1;

				long end = chunkSize > 0 ? ((i + 1) * chunkSize) - 1 : -1;

				if (end >= 0 && total > 0 && end > total - 1)
					end = total - 1;

				long length = start >= 0 && end >= start ? end - start + 1 : -1;

				rows.Add(new ChunkDetail
				{
					Index = i,
					StartByte = start,
					EndByte = end,
					Length = length,
					State = states[i]
				});
			}

			return rows;
		}
	}
}
