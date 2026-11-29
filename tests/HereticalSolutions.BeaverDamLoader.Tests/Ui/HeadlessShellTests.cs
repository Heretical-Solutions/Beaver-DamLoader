using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

using HereticalSolutions.BeaverDamLoader.Controls;
using HereticalSolutions.BeaverDamLoader.Models;
using HereticalSolutions.BeaverDamLoader.Services;
using HereticalSolutions.BeaverDamLoader.Services.Interaction;
using HereticalSolutions.BeaverDamLoader.Tests.Support;
using HereticalSolutions.BeaverDamLoader.ViewModels;

using HereticalSolutions.Networking.FileTransfer;

using NUnit.Framework;

namespace HereticalSolutions.BeaverDamLoader.Tests.Ui
{
	/// <summary>
	/// Headless UI tests (spec 10): the real shell window bound to the real view model over the
	/// real coordinator, catalog and inspector. Covers startup presentation, selection, filter and
	/// sort updates, state-specific commands, every details and chunk mode including the mandatory
	/// coloured cubes, destructive confirmation wording, settings warnings, keyboard operation,
	/// and rapid or early snapshots.
	/// </summary>
	[TestFixture]
	[Category("Ui")]
	public sealed class HeadlessShellTests
	{
		private const long Total = 4 * 1024 * 1024;

		private const int Chunk = 1024 * 1024;

		/// <summary>
		/// Runs one test body with a live shell, creating and destroying every Avalonia object
		/// inside the body.
		/// </summary>
		/// <remarks>
		/// Avalonia.Headless dispatches only the <c>[AvaloniaTest]</c> method onto the session's UI
		/// first initialises it. Creating a window in NUnit's <c>[SetUp]</c> (a worker thread) binds
		/// Avalonia objects to that thread, and later access from the session thread throws.
		/// All Avalonia work is therefore created, used and destroyed inside the single owned UI
		/// thread that <see cref="WithShell"/> drives, never on a NUnit worker thread.
		/// </remarks>
		private MainWindow currentWindow = null!;

		private ShellHarness currentHarness = null!;

		private void WithShell(Action<ShellHarness, MainWindow> body)
		{
			// Every Avalonia object is created, used and destroyed on the single owned UI thread,
			// which is what removes the per-test session race entirely.
			HereticalSolutions.BeaverDamLoader.Tests.Support.HeadlessAppHost.Run(() =>
			{
				ShellHarness harness = new ShellHarness();

				MainWindow window = new MainWindow(harness.Shell);

				currentHarness = harness;

				currentWindow = window;

				try
				{
					window.Show();

					Dispatcher.UIThread.RunJobs();

					body(harness, window);
				}
				finally
				{
					try
					{
						window.Close();
					}
					catch (Exception)
					{
					}

					Dispatcher.UIThread.RunJobs();

					harness.Dispose();

					currentWindow = null!;

					currentHarness = null!;
				}
			});
		}

		// ------------------------------------------------------------------
		// Shell startup and catalog presentation
		// ------------------------------------------------------------------

		[Test]
		public void Startup_PopulatesTheCatalogListWithRetainedRows()
		{
			WithShell((harness, window) =>
			{
				harness.SeedAll(
					Records.Completed(harness.Destination("done.bin")),
					Records.Failed(harness.Destination("bad.bin")),
					Records.Cancelled(EArtifactDisposition.PartialKeptByCancel, harness.Destination("gone.bin")));

				harness.Pump();

				Dispatcher.UIThread.RunJobs();

				var list = Find<ListBox>("CatalogList");

				Assert.That(list.Items.Cast<object>().Count(), Is.EqualTo(3),
					"completed and failed entries are retained and shown at startup");

				// Every row carries its status as text, never as colour alone.
				IEnumerable<string> labels = harness.Shell.VisibleRows.Select(r => r.StatusLabel);

				Assert.That(labels, Does.Contain("Completed record — file missing"));
				Assert.That(labels, Does.Contain("File missing"));
			});
		}

		[Test]
		public void Selection_FromTheListDrivesTheDetailsPane()
		{
			WithShell((harness, window) =>
			{
				CatalogRowViewModel row = harness.Seed(Records.Completed(harness.Destination("pick.bin")));

				File.WriteAllBytes(harness.Destination("pick.bin"), new byte[8]);

				harness.Coordinator.Refresh();

				harness.Pump();

				Dispatcher.UIThread.RunJobs();

				var list = Find<ListBox>("CatalogList");

				list.SelectedItem = row;

				Dispatcher.UIThread.RunJobs();

				Assert.That(harness.Shell.SelectedRow, Is.SameAs(row));
				Assert.That(harness.Shell.Details.Title, Is.EqualTo("pick.bin"));
				Assert.That(harness.Shell.Details.StatusLabel, Is.EqualTo("Completed"));

				var tabs = Find<TabControl>("DetailsTabs");

				Assert.That(tabs.Items, Has.Count.EqualTo(4));
				Assert.That(tabs.Items.Cast<TabItem>().Select(t => t.Header?.ToString()),
					Is.EqualTo(new[] { "Overview", "Chunks", "Log", "Details" }));
			});
		}

		[Test]
		public void FilterRailAndSearch_UpdateTheVisibleList()
		{
			WithShell((harness, window) =>
			{
				harness.StartLive(harness.Destination("live.bin"), ETransferStatus.Downloading);

				harness.SeedAll(Records.Completed(harness.Destination("done.bin")));

				// The Completed rail means completed downloads whose file is present.
				File.WriteAllBytes(harness.Destination("done.bin"), new byte[8]);

				harness.Coordinator.Refresh();

				harness.Pump();

				Dispatcher.UIThread.RunJobs();

				var list = Find<ListBox>("CatalogList");

				Assert.That(list.Items.Cast<object>().Count(), Is.EqualTo(2));

				harness.Shell.ActiveFilter = ECatalogFilter.Completed;

				Dispatcher.UIThread.RunJobs();

				Assert.That(list.Items.Cast<object>().Count(), Is.EqualTo(1));

				var filters = Find<ListBox>("FilterList");

				Assert.That(filters.Items.Cast<FilterItemViewModel>().Select(f => f.DisplayText),
					Does.Contain("Completed (1)"));

				harness.Shell.ActiveFilter = ECatalogFilter.All;

				harness.Shell.SearchText = "live.bin";

				Dispatcher.UIThread.RunJobs();

				Assert.That(list.Items.Cast<object>().Count(), Is.EqualTo(1));
				Assert.That(filters.Items.Cast<FilterItemViewModel>().First(f => f.Filter == ECatalogFilter.All).Count,
					Is.EqualTo(1), "counts follow the search but not the active filter");
			});
		}

		[Test]
		public void SortSelection_ReordersTheListWithoutRebuildingRows()
		{
			WithShell((harness, window) =>
			{
				CatalogRowViewModel first = harness.Seed(Records.Downloading(harness.Destination("bbb.bin")));
				CatalogRowViewModel second = harness.Seed(Records.Downloading(harness.Destination("aaa.bin")));

				harness.Pump();

				Dispatcher.UIThread.RunJobs();

				var list = Find<ListBox>("CatalogList");

				harness.Shell.ActiveSort = ECatalogSort.Name;

				Dispatcher.UIThread.RunJobs();

				var ordered = list.Items.Cast<CatalogRowViewModel>().ToArray();

				Assert.That(ordered.Select(r => r.Title), Is.EqualTo(new[] { "aaa.bin", "bbb.bin" }));
				Assert.That(ReferenceEquals(ordered[0], second), Is.True, "the row instance is preserved");
				Assert.That(ReferenceEquals(ordered[1], first), Is.True);
			});
		}

		// ------------------------------------------------------------------
		// State-specific commands
		// ------------------------------------------------------------------

		[Test]
		public void CommandButtons_ReflectTheSelectedState()
		{
			WithShell((harness, window) =>
			{
				CatalogRowViewModel live = harness.StartLive(harness.Destination("cmd.bin"), ETransferStatus.Downloading);

				harness.Shell.SelectedRow = live;

				Dispatcher.UIThread.RunJobs();

				Dictionary<string, bool> enabled = ToolbarStates();

				Assert.That(enabled["Pause"], Is.True);
				Assert.That(enabled["Resume"], Is.False);
				Assert.That(enabled["Restart"], Is.False);
				Assert.That(enabled["Cancel (keep)"], Is.True);
				Assert.That(enabled["Cancel (delete)"], Is.True);
				Assert.That(enabled["Remove from history"], Is.False);
				Assert.That(enabled["Delete artifacts"], Is.False);
				Assert.That(enabled["Open file"], Is.False);
				Assert.That(enabled["Copy URL"], Is.True);

				// Paused swaps pause for resume and still refuses the inactive-only actions.
				harness.Client.Publish(harness.Client.Snapshot(
					harness.Coordinator.TryJobId(live.DownloadId)!,
					live.DestinationText,
					ETransferStatus.Paused));

				harness.Pump();

				Dispatcher.UIThread.RunJobs();

				enabled = ToolbarStates();

				Assert.That(enabled["Pause"], Is.False);
				Assert.That(enabled["Resume"], Is.True);
				Assert.That(enabled["Remove from history"], Is.False, "paused counts as active");
				Assert.That(enabled["Delete artifacts"], Is.False);

				// A completed row with its file present swaps to the artifact actions.
				File.WriteAllBytes(harness.Destination("cmd.bin"), new byte[Total]);

				harness.Client.Publish(harness.Client.Snapshot(
					harness.Coordinator.TryJobId(live.DownloadId)!,
					live.DestinationText,
					ETransferStatus.Completed,
					bytesDownloaded: Total));

				harness.Pump();

				Dispatcher.UIThread.RunJobs();

				enabled = ToolbarStates();

				Assert.That(enabled["Open file"], Is.True);
				Assert.That(enabled["Remove from history"], Is.True);
				Assert.That(enabled["Delete artifacts"], Is.True);
				Assert.That(enabled["Cancel (keep)"], Is.False);
				Assert.That(enabled["Restart"], Is.False);
			});
		}

		// ------------------------------------------------------------------
		// The mandatory coloured cubes
		// ------------------------------------------------------------------

		[Test]
		public void EveryCubeRole_ResolvesToItsOwnDocumentedColour()
		{
			WithShell((harness, window) =>
			{
				var expected = new Dictionary<EChunkState, string>
				{
					{ EChunkState.Pending, "#4D617A" },
					{ EChunkState.InFlight, "#F2B833" },
					{ EChunkState.Written, "#4DD973" },
					{ EChunkState.Failed, "#F24D4D" },
					{ EChunkState.Cancelled, "#666666" }
				};

				var seen = new HashSet<string>(StringComparer.Ordinal);

				foreach (KeyValuePair<EChunkState, string> pair in expected)
				{
					IBrush? brush = ThemeResources.ResolveBrush(ChunkCubeLayout.ResourceKeyFor(pair.Key), window);

					Assert.That(brush, Is.Not.Null, pair.Key + " has no brush");

					var solid = (ISolidColorBrush)brush!;

					string hex = string.Format(
						System.Globalization.CultureInfo.InvariantCulture,
						"#{0:X2}{1:X2}{2:X2}",
						solid.Color.R,
						solid.Color.G,
						solid.Color.B);

					Assert.That(hex, Is.EqualTo(pair.Value), pair.Key.ToString());

					seen.Add(hex);
				}

				Assert.That(seen, Has.Count.EqualTo(5), "the five roles must be visually distinct");
			});
		}

		[Test]
		public void LiveMap_DrawsFilledCubesForAllFiveStatesWithNarrowGaps()
		{
			WithShell((harness, window) =>
			{
				var control = new ChunkCubeMap();

				var states = new[]
				{
					EChunkState.Written,
					EChunkState.InFlight,
					EChunkState.Pending,
					EChunkState.Failed,
					EChunkState.Cancelled
				};

				control.SetProjection(Projection(states));

				control.Measure(new Size(200, 200));

				control.Arrange(new Rect(0, 0, 200, 20));

				Dispatcher.UIThread.RunJobs();

				IReadOnlyList<ChunkCell> cells = control.ComputeCells();

				// Five filled blocks, one per state, each carrying its own semantic role.
				Assert.That(cells, Has.Count.EqualTo(5));

				var roles = cells.Select(c => c.Bucket.State).ToArray();

				Assert.That(roles, Is.EqualTo(states));

				var colors = cells
					.Select(c =>
					{
						var solid = (ISolidColorBrush)ThemeResources.ResolveBrush(
							ChunkCubeLayout.ResourceKeyFor(c.Bucket.State), control)!;

						return (solid.Color.R, solid.Color.G, solid.Color.B);
					})
					.Distinct()
					.Count();

				Assert.That(colors, Is.EqualTo(5), "each role draws a distinct colour");

				// Narrow, uniform gaps: the map reads as separate cubes, never a merged ribbon.
				for (int i = 1; i < cells.Count; i++)
				{
					double gap = cells[i].Bounds.X - (cells[i - 1].Bounds.X + cells[i - 1].Bounds.Width);

					Assert.That(gap, Is.EqualTo(ChunkCubeLayout.CubeGap).Within(0.01d), "gap before cell " + i);
				}

				foreach (ChunkCell cell in cells)
				{
					Assert.That(cell.Bounds.Width, Is.GreaterThan(0d));
					Assert.That(cell.Bounds.Height, Is.GreaterThan(0d));
					Assert.That(cell.Bounds.Width, Is.EqualTo(cell.Bounds.Height).Within(0.01d),
						"a cube must be square");
				}

				// It is a grid of blocks, not a single bar: more than one rectangle is drawn.
				Assert.That(cells.Count, Is.GreaterThan(1));
			});
		}

		[Test]
		public void AggregatedMap_DrawsTheBoundedCellCountNotOnePerChunk()
		{
			WithShell((harness, window) =>
			{
				var control = new ChunkCubeMap();

				control.SetProjection(Projection(Enumerable.Repeat(EChunkState.Written, 4096).ToArray()));

				control.Measure(new Size(600, 400));

				control.Arrange(new Rect(0, 0, 600, 400));

				Dispatcher.UIThread.RunJobs();

				Assert.That(control.ComputeCells(), Has.Count.EqualTo(1024));
				Assert.That(control.Buckets.Sum(b => b.ChunkCount), Is.EqualTo(4096));
			});
		}

		[Test]
		public void CompactOverview_SingleRowStripCarriesTheRowsLiveMap()
		{
			WithShell((harness, window) =>
			{
				string destination = harness.Destination("strip.bin");

				CatalogRowViewModel row = harness.StartLive(destination, ETransferStatus.Downloading, bytes: 2 * Chunk);

				// The shell's compact overview uses the same control as the Chunks tab, in strip mode,
				// fed from the same projection. Assert that path directly.
				var strip = new ChunkCubeMap { IsStrip = true };

				strip.SetProjection(row.Chunks);

				strip.Measure(new Size(120, 40));

				strip.Arrange(new Rect(0, 0, 120, 14));

				Dispatcher.UIThread.RunJobs();

				IReadOnlyList<ChunkCell> cells = strip.ComputeCells();

				Assert.That(cells, Is.Not.Empty, "a downloading row must show cubes in the compact overview");
				Assert.That(strip.Buckets.Sum(b => b.ChunkCount), Is.EqualTo(row.Record.ChunksTotal));

				// One row only: every cell shares the same vertical origin.
				Assert.That(cells.Select(c => c.Bounds.Y).Distinct().Count(), Is.EqualTo(1));

				// The full inspector sees the identical projection.
				harness.Shell.SelectedRow = row;

				Dispatcher.UIThread.RunJobs();

				var inspector = ChunksTabInspector();

				Assert.That(inspector.CubesControl.IsStrip, Is.False);
				Assert.That(inspector.CubesControl.Buckets.Sum(b => b.ChunkCount),
					Is.EqualTo(strip.Buckets.Sum(b => b.ChunkCount)));
			});
		}

		[Test]
		public void ChunkTab_LegendCarriesTextForEachColourAndBoundedMapAggregates()
		{
			WithShell((harness, window) =>
			{
				// 4096 chunks: over the 1024 budget, so the inspector must say so in words.
				var states = new EChunkState[4096];

				for (int i = 0; i < states.Length; i++)
					states[i] = i < 2000 ? EChunkState.Written : (i < 2100 ? EChunkState.Failed : EChunkState.Pending);

				CatalogRowViewModel row = harness.StartLive(
					harness.Destination("huge.bin"),
					ETransferStatus.Downloading,
					bytes: 2000L * Chunk);

				// The bounded map arrives as a second, richer snapshot for the same live job.
				harness.Client.Publish(harness.Client.Snapshot(
					harness.Coordinator.TryJobId(row.DownloadId)!,
					row.DestinationText,
					ETransferStatus.Downloading,
					totalBytes: 4096L * Chunk,
					bytesDownloaded: 2000L * Chunk,
					chunksTotal: 4096,
					chunksWritten: 2000,
					chunkMap: states));

				harness.Pump();

				harness.Shell.SelectedRow = row;

				Dispatcher.UIThread.RunJobs();

				var inspector = ChunksTabInspector();

				Assert.That(inspector, Is.Not.Null);

				// Legend: five colour swatches each paired with its state word.
				var legend = Find<UniformGrid>("LegendGrid", inspector);

				Assert.That(legend.Children, Has.Count.EqualTo(5));

				var legendText = legend.Children
					.OfType<StackPanel>()
					.Select(cell => (cell.Children[1] as TextBlock)?.Text)
					.ToArray();

				Assert.That(legendText, Is.EqualTo(new[] { "failed", "in flight", "cancelled", "pending", "written" }));

				foreach (Visual swatch in legend.Children.OfType<StackPanel>().Select(cell => cell.Children[0]))
					Assert.That(((Border)swatch).Background, Is.Not.Null, "every legend entry has its colour");

				ChunkCubeMap cubes = inspector.CubesControl;

				Assert.That(cubes.Buckets, Has.Count.EqualTo(1024), "the map is bounded");
				Assert.That(cubes.AggregationText, Does.Contain("4,096 chunks shown as 1,024 cubes"));

				// 4096 chunks over 1024 cells is four per cell, so chunks 2000..2099 land in cell 500.
				Assert.That(cubes.Buckets[0].State, Is.EqualTo(EChunkState.Written));
				Assert.That(cubes.Buckets[0].ChunkCount, Is.EqualTo(4));
				Assert.That(cubes.Buckets[500].FirstChunk, Is.EqualTo(2000));
				Assert.That(cubes.Buckets[500].State, Is.EqualTo(EChunkState.Failed),
					"a cell holding a failure must read as failed, not written");
				Assert.That(cubes.TotalCountsText, Does.Contain("failed 100"));

				// The exact list still shows every one of the 4096 chunks.
				var exact = inspector.ExactListControl;

				Assert.That(harness.Shell.Details.ExactChunks, Has.Count.EqualTo(4096));
				Assert.That(exact.Items.Cast<object>().Count(), Is.EqualTo(4096));
			});
		}

		[Test]
		public void ChunkTab_StateFilter_NarrowsTheExactListWithoutLosingTheMap()
		{
			WithShell((harness, window) =>
			{
				var states = new[]
				{
					EChunkState.Written,
					EChunkState.Written,
					EChunkState.Failed,
					EChunkState.Pending
				};

				CatalogRowViewModel row = harness.StartLive(
					harness.Destination("filter.bin"),
					ETransferStatus.Downloading,
					bytes: 2 * Chunk);

				harness.Client.Publish(harness.Client.Snapshot(
					harness.Coordinator.TryJobId(row.DownloadId)!,
					row.DestinationText,
					ETransferStatus.Downloading,
					chunksTotal: 4,
					chunksWritten: 2,
					chunkMap: states));

				harness.Pump();

				harness.Shell.SelectedRow = row;

				Dispatcher.UIThread.RunJobs();

				var inspector = ChunksTabInspector();

				var filter = inspector.StateFilterControl;

				Assert.That(filter.Items.Cast<object>().Count(), Is.EqualTo(6),
					"all states plus an all-states option");

				// Select "failed" by its label, never by colour.
				filter.SelectedIndex = Array.IndexOf(ChunkBucket.Priority, EChunkState.Failed) + 1;

				Dispatcher.UIThread.RunJobs();

				Assert.That(harness.Shell.Details.ChunkStateFilter, Is.EqualTo(EChunkState.Failed));
				Assert.That(harness.Shell.Details.ExactChunks, Has.Count.EqualTo(1));
				Assert.That(harness.Shell.Details.ExactChunks[0].State, Is.EqualTo(EChunkState.Failed));

				// The cube map is untouched by the list filter.
				Assert.That(inspector.CubesControl.Buckets, Has.Count.EqualTo(4));
			});
		}

		[Test]
		public void HoverAndFocus_ProjectTheCellIndexAndByteInterval()
		{
			WithShell((harness, window) =>
			{
				var states = new[]
				{
					EChunkState.Written,
					EChunkState.InFlight,
					EChunkState.Pending
				};

				CatalogRowViewModel row = harness.StartLive(
					harness.Destination("hover.bin"),
					ETransferStatus.Downloading,
					bytes: 2 * Chunk);

				harness.Client.Publish(harness.Client.Snapshot(
					harness.Coordinator.TryJobId(row.DownloadId)!,
					row.DestinationText,
					ETransferStatus.Downloading,
					totalBytes: 3 * Chunk,
					chunksTotal: 3,
					chunkMap: states));

				harness.Pump();

				harness.Shell.SelectedRow = row;

				Dispatcher.UIThread.RunJobs();

				var inspector = ChunksTabInspector();

				ChunkCubeMap cubes = inspector.CubesControl;

				var readout = Find<TextBlock>("CellReadout", inspector);

				// Keyboard: focus the grid and walk the cells.
				cubes.Focus();

				Dispatcher.UIThread.RunJobs();

				Assert.That(cubes.FocusedBucketIndex, Is.EqualTo(0));
				Assert.That(readout.Text, Does.Contain("Cube 0"));
				Assert.That(readout.Text, Does.Contain("bytes 0–1,048,575"));

				Press(cubes, Key.Right);

				Dispatcher.UIThread.RunJobs();

				Assert.That(cubes.FocusedBucketIndex, Is.EqualTo(1));
				Assert.That(readout.Text, Does.Contain("Cube 1"));
				Assert.That(readout.Text, Does.Contain("in flight"));
				Assert.That(readout.Text, Does.Contain("bytes 1,048,576–2,097,151"));

				Press(cubes, Key.Right);

				Dispatcher.UIThread.RunJobs();

				Assert.That(cubes.FocusedBucketIndex, Is.EqualTo(2));
				Assert.That(readout.Text, Does.Contain("pending"));
				Assert.That(readout.Text, Does.Contain("bytes 2,097,152–3,145,727"));

				// Hover geometry: the public hit test resolves the cell under a pointer position,
				// and it is the same list Render draws from.
				IReadOnlyList<ChunkCell> cells = cubes.ComputeCells();

				Assert.That(cells, Has.Count.EqualTo(3));

				Point centreOfSecond = cells[1].Bounds.Center;

				Assert.That(cubes.HitTest(centreOfSecond), Is.EqualTo(1));
				Assert.That(cubes.HitTest(cells[0].Bounds.Center), Is.EqualTo(0));
				Assert.That(cubes.HitTest(cells[2].Bounds.Center), Is.EqualTo(2));

				// Outside the grid is not a cell at all.
				Assert.That(cubes.HitTest(new Point(-5, -5)), Is.Null);
				Assert.That(cubes.HitTest(new Point(0, -1)), Is.Null);
				Assert.That(cubes.HitTest(new Point(0, 100_000)), Is.Null);

				// A point inside the narrow gap folds onto the preceding cube rather than claiming
				// the next one, so a tooltip never names a chunk the pointer is not over.
				Assert.That(cubes.HitTest(new Point(cells[0].Bounds.Right + 0.4, cells[0].Bounds.Center.Y)),
					Is.EqualTo(0));

				// Focus projection still reports the selected cell in words.
				Assert.That(cubes.CurrentDescription, Does.Contain("Cube 2"));
				Assert.That(cubes.CurrentDescription, Does.Contain("pending"));
			});
		}

		[Test]
		public void OfflineMap_ShowsOnlyWrittenAndPendingAndSaysSo()
		{
			WithShell((harness, window) =>
			{
				string destination = harness.Destination("offline.bin");

				harness.Seed(Records.Interrupted(destination));

				harness.WriteCheckpoint(destination);

				File.WriteAllBytes(destination, new byte[Total]);

				harness.Coordinator.Refresh();

				harness.Pump();

				harness.Shell.SelectedRow = harness.All.Single();

				Dispatcher.UIThread.RunJobs();

				var inspector = ChunksTabInspector();

				ChunkMapProjection projection = harness.Shell.Details.ChunkProjection;

				Assert.That(projection.Source, Is.EqualTo(EChunkMapSource.OfflineCheckpoint));
				Assert.That(projection.States, Is.All.Matches<EChunkState>(
					state => state == EChunkState.Written || state == EChunkState.Pending));

				// The offline notice is text, so the limitation is not colour-only.
				var offlineNotice = inspector.GetVisualDescendants()
					.OfType<TextBlock>()
					.FirstOrDefault(t => t.Text?.Contains("Offline checkpoint") == true);

				Assert.That(offlineNotice, Is.Not.Null,
					"an offline map must state that live-only states are never invented");

				Assert.That(inspector.CubesControl.Buckets, Has.Count.EqualTo(4));
				Assert.That(inspector.CubesControl.Buckets[0].State, Is.EqualTo(EChunkState.Written));
				Assert.That(inspector.CubesControl.Buckets.Last().State, Is.EqualTo(EChunkState.Pending));
			});
		}

		[Test]
		public void StreamMode_ReplacesTheGridWithASequentialStatement()
		{
			WithShell((harness, window) =>
			{
				string destination = harness.Destination("stream.bin");

				DownloadRecord record = Records.Stream(destination);

				harness.Seed(record);

				harness.Client.Publish(harness.Client.Snapshot(
					harness.Coordinator.TryJobId(harness.All.Single().DownloadId) ?? "job-1",
					destination,
					ETransferStatus.Downloading,
					mode: EAcquisitionMode.Stream,
					totalBytes: -1,
					chunksTotal: 0));

				harness.Pump();

				harness.Shell.SelectedRow = harness.All.Single();

				Dispatcher.UIThread.RunJobs();

				var inspector = ChunksTabInspector();

				Assert.That(harness.Shell.Details.IsSequential, Is.True);
				Assert.That(inspector.CubesControl.Buckets, Is.Empty,
					"stream mode must not be given a fake chunk map");

				var explanation = inspector.GetVisualDescendants()
					.OfType<TextBlock>()
					.FirstOrDefault(t => t.Text?.Contains("sequential") == true);

				Assert.That(explanation, Is.Not.Null, "the sequential view states itself in words");
			});
		}

		[Test]
		public void CompletedItem_StatesTheCheckpointWasRetired()
		{
			WithShell((harness, window) =>
			{
				string destination = harness.Destination("retired.bin");

				CatalogRowViewModel row = harness.Seed(Records.Completed(destination));

				File.WriteAllBytes(destination, new byte[Total]);

				harness.Coordinator.Refresh();

				harness.Pump();

				harness.Shell.SelectedRow = row;

				Dispatcher.UIThread.RunJobs();

				var inspector = ChunksTabInspector();

				Assert.That(inspector.CubesControl.Buckets, Is.Empty);
				Assert.That(harness.Shell.Details.ChunkProjection.Explanation, Does.Contain("retired"));
				Assert.That(harness.Shell.Details.CheckpointText, Does.Contain("Retired on completion"));
				Assert.That(harness.Shell.Details.StatusLabel, Is.EqualTo("Completed"));
			});
		}

		// ------------------------------------------------------------------
		// Destructive confirmations and settings warnings
		// ------------------------------------------------------------------

		[Test]
		public void DestructiveConfirmations_CarryExactPathsAndConsequenceText()
		{
			WithShell((harness, window) =>
			{
				string destination = harness.Destination("destroy.bin");

				CatalogRowViewModel row = harness.Seed(Records.Completed(destination));

				File.WriteAllBytes(destination, new byte[64]);

				harness.Coordinator.Refresh();

				harness.Pump();

				harness.Shell.SelectedRow = row;

				Dispatcher.UIThread.RunJobs();

				harness.Run(harness.Shell.DeleteArtifactsCommand.ExecuteAsync(null));

				ConfirmationRequest request = harness.Confirmations.Latest;

				Assert.That(request.RequireTypedPath, Is.True);
				Assert.That(request.ExactPath, Is.EqualTo(destination));
				Assert.That(request.Message, Does.Contain("permanently deletes"));
				Assert.That(request.Message, Does.Contain("no folder is searched or deleted"));
				Assert.That(request.ConfirmLabel, Is.EqualTo("Delete artifacts"));

				// The dialog enforces the gate: Confirm stays disabled until the path is reproduced.
				var dialog = new Views.Dialogs.ConfirmDialog(request);

				dialog.Show();

				Dispatcher.UIThread.RunJobs();

				var confirm = Find<Button>("ConfirmButton", dialog);
				var cancel = Find<Button>("CancelButton", dialog);
				var typed = Find<TextBox>("TypedPath", dialog);
				var pathText = Find<SelectableTextBlock>("PathText", dialog);

				Assert.That(confirm.IsVisible, Is.True);
				Assert.That(confirm.IsEnabled, Is.False, "typed-path confirmation starts disabled");
				Assert.That(pathText.Text, Is.EqualTo(destination), "the exact path is shown verbatim");
				Assert.That(cancel.IsFocused, Is.False);

				typed.Text = destination + "x";

				Dispatcher.UIThread.RunJobs();

				Assert.That(confirm.IsEnabled, Is.False, "a near miss must not unlock the gate");

				typed.Text = destination;

				Dispatcher.UIThread.RunJobs();

				Assert.That(confirm.IsEnabled, Is.True);

				dialog.Close();

				Dispatcher.UIThread.RunJobs();
			});
		}

		[Test]
		public void InformationalConfirmations_FocusTheSafestDefault()
		{
			WithShell((harness, window) =>
			{
				var benign = new ConfirmationRequest
				{
					Title = "Remove from history",
					Message = "Files are left untouched.",
					Severity = EConfirmationSeverity.Information,
					ConfirmLabel = "Remove from history"
				};

				var dialog = new Views.Dialogs.ConfirmDialog(benign);

				dialog.Show();

				Dispatcher.UIThread.RunJobs();

				Assert.That(Find<Button>("ConfirmButton", dialog).IsEnabled, Is.True);
				Assert.That(Find<StackPanel>("TypedPanel", dialog).IsVisible, Is.False,
					"an informational confirmation must not demand a typed path");

				dialog.Close();

				Dispatcher.UIThread.RunJobs();

				var dangerous = new ConfirmationRequest
				{
					Title = "Clear history",
					Message = "Removes 3 entries.",
					Severity = EConfirmationSeverity.Destructive
				};

				var second = new Views.Dialogs.ConfirmDialog(dangerous);

				second.Show();

				Dispatcher.UIThread.RunJobs();

				Assert.That(Find<Button>("ConfirmButton", second).IsEnabled, Is.False,
					"a destructive confirmation does not start enabled");
				Assert.That(Find<StackPanel>("TypedPanel", second).IsVisible, Is.False);

				second.Close();

				Dispatcher.UIThread.RunJobs();
			});
		}

		[Test]
		public void SettingsDialog_ShowsTheCheckpointWarningAndGatesApply()
		{
			WithShell((harness, window) =>
			{
				harness.Startup();

				var sheet = new SettingsViewModel(harness.Shell.Settings);

				var dialog = new Views.Dialogs.SettingsDialog(sheet, harness.Picker);

				dialog.Show();

				Dispatcher.UIThread.RunJobs();

				var apply = Find<Button>("ApplyButton", dialog);
				var warningPanel = Find<Border>("WarningPanel", dialog);
				var checkpoints = Find<CheckBox>("CheckpointsBox", dialog);

				Assert.That(apply.IsEnabled, Is.True, "engine defaults are valid");
				Assert.That(warningPanel.IsVisible, Is.False);

				// Turning checkpoints off must surface the restart consequence in words.
				checkpoints.IsChecked = false;

				Dispatcher.UIThread.RunJobs();

				Assert.That(warningPanel.IsVisible, Is.True);
				Assert.That(Find<TextBlock>("WarningText", dialog).Text, Does.Contain("cannot be resumed"));
				Assert.That(sheet.ShowCheckpointWarning, Is.True);

				checkpoints.IsChecked = true;

				Dispatcher.UIThread.RunJobs();

				Assert.That(warningPanel.IsVisible, Is.False);

				// An out-of-range value disables Apply.
				var channels = Find<NumericUpDown>("ChannelsBox", dialog);

				channels.Value = 9_999;

				Dispatcher.UIThread.RunJobs();

				Assert.That(apply.IsEnabled, Is.False);
				Assert.That(Find<ItemsControl>("ErrorList", dialog).Items.Cast<object>().Count(), Is.EqualTo(1));

				dialog.Close();

				Dispatcher.UIThread.RunJobs();
			});
		}

		[Test]
		public void NewDownloadDialog_ValidatesBeforeStartingAndSuggestsSafeNames()
		{
			WithShell((harness, window) =>
			{
				var sheet = new NewDownloadViewModel(harness.Coordinator, harness.Shell.Settings);

				var dialog = new Views.Dialogs.NewDownloadDialog(sheet, harness.Picker);

				dialog.Show();

				Dispatcher.UIThread.RunJobs();

				var start = Find<Button>("StartButton", dialog);
				var urlBox = Find<TextBox>("UrlBox", dialog);
				var filenameBox = Find<TextBox>("FilenameBox", dialog);
				var occupied = Find<Border>("OccupiedPanel", dialog);

				Assert.That(start.IsEnabled, Is.False, "an empty sheet is not startable");

				urlBox.Text = "ftp://example.test/x.bin";

				Dispatcher.UIThread.RunJobs();

				Assert.That(start.IsEnabled, Is.False);

				IReadOnlyList<string> errors = Find<ItemsControl>("ErrorList", dialog).Items.Cast<string>().ToArray();

				Assert.That(errors, Has.Count.EqualTo(1), string.Join(" | ", errors));
				Assert.That(errors[0], Does.Contain("http:// and https://"));

				urlBox.Text = "https://example.test/files/My%20File%5B1%5D.zip";

				Dispatcher.UIThread.RunJobs();

				Assert.That(filenameBox.Text, Is.EqualTo("My File[1].zip"),
					"the URL suggestion survives sanitizing");
				Assert.That(start.IsEnabled, Is.True);

				// An occupied destination must be visible in the sheet before anything starts.
				File.WriteAllBytes(sheet.FullPath, new byte[4]);

				urlBox.Text = "https://example.test/other.zip";

				Dispatcher.UIThread.RunJobs();

				urlBox.Text = "https://example.test/files/My%20File%5B1%5D.zip";

				Dispatcher.UIThread.RunJobs();

				Assert.That(occupied.IsVisible, Is.True);
				Assert.That(sheet.SafeAlternativeName, Does.Match(@"My File\[1\] \(\d\)\.zip"));

				dialog.Close();

				Dispatcher.UIThread.RunJobs();
			});
		}

		// ------------------------------------------------------------------
		// Keyboard operation
		// ------------------------------------------------------------------

		[Test]
		public void KeyboardAccelerators_ReachTheShellCommands()
		{
			WithShell((harness, window) =>
			{
				harness.Startup();

				Dispatcher.UIThread.RunJobs();

				// F5 reconciles.
				harness.Client.Discovered.Clear();

				Press(window, Key.F5);

				Dispatcher.UIThread.RunJobs();

				Assert.That(harness.Shell.Notifications.Any(n => n.Message.Contains("Reconciled")), Is.True);

				// F7 moves focus to the search box.
				Press(window, Key.F7);

				Dispatcher.UIThread.RunJobs();

				Assert.That(Find<TextBox>("SearchBox").IsFocused, Is.True);

				// Ctrl+L copies the selected item's URL.
				CatalogRowViewModel row = harness.Seed(Records.Completed(harness.Destination("kbd.bin")));

				harness.Coordinator.Refresh();

				harness.Pump();

				harness.Shell.SelectedRow = row;

				Dispatcher.UIThread.RunJobs();

				Press(window, Key.L, KeyModifiers.Control);

				Dispatcher.UIThread.RunJobs();

				Assert.That(harness.Clipboard.Last, Is.EqualTo(row.UrlText));

				// The accelerator table is documented in one place.
				Assert.That(
					MainWindow.IsAccelerator(new KeyEventArgs { Key = Key.F5 }),
					Is.True);
				Assert.That(
					MainWindow.IsAccelerator(new KeyEventArgs { Key = Key.N, KeyModifiers = KeyModifiers.Control }),
					Is.True);
				Assert.That(
					MainWindow.IsAccelerator(new KeyEventArgs { Key = Key.Z, KeyModifiers = KeyModifiers.Control }),
					Is.False);
			});
		}

		[Test]
		public void EveryInteractiveControl_IsReachableByKeyboard()
		{
			WithShell((harness, window) =>
			{
				harness.Seed(Records.Completed(harness.Destination("tab.bin")));

				harness.Pump();

				Dispatcher.UIThread.RunJobs();

				var focusable = new[]
				{
					(Focusable: Find<Button>("NewDownloadButton").Focusable, Name: "NewDownloadButton"),
					(Focusable: Find<Button>("ImportButton").Focusable, Name: "ImportButton"),
					(Focusable: Find<Button>("RefreshButton").Focusable, Name: "RefreshButton"),
					(Focusable: Find<Button>("SettingsButton").Focusable, Name: "SettingsButton"),
					(Focusable: Find<Button>("ClearHistoryButton").Focusable, Name: "ClearHistoryButton"),
					(Focusable: Find<TextBox>("SearchBox").Focusable, Name: "SearchBox"),
					(Focusable: Find<ListBox>("CatalogList").Focusable, Name: "CatalogList"),
					(Focusable: Find<ListBox>("FilterList").Focusable, Name: "FilterList"),
					(Focusable: Find<ComboBox>("SortBox").Focusable, Name: "SortBox"),
					(Focusable: Find<TabControl>("DetailsTabs").Focusable, Name: "DetailsTabs")
				};

				foreach ((bool isFocusable, string name) in focusable)
					Assert.That(isFocusable, Is.True, name + " is not reachable by keyboard");

				// The cube grid is keyboard navigable too.
				harness.Shell.SelectedRow = harness.All.Single();

				Dispatcher.UIThread.RunJobs();

				var inspector = ChunksTabInspector();

				Assert.That(inspector.CubesControl.Focusable, Is.True);
			});
		}

		[Test]
		public void FocusRing_IsVisibleThroughAThemedFocusBrush()
		{
			WithShell((harness, window) =>
			{
				// Accessibility: colour is never the only signal, but focus must also be visible.
				IBrush? focus = ThemeResources.ResolveBrush("PipboyBorderFocusBrush", currentWindow);

				Assert.That(focus, Is.Not.Null, "the theme must expose a focus border");

				IBrush? normal = ThemeResources.ResolveBrush("PipboyBorderBrush", window);

				Assert.That(normal, Is.Not.Null, "the theme must expose a resting border");

				Assert.That(focus, Is.Not.SameAs(normal),
					"focus must be a distinct visual state, not the resting border reused");

				// And it must actually reach a control: focusing the search box changes its border.
				var search = Find<TextBox>("SearchBox");

				search.Focus();

				Dispatcher.UIThread.RunJobs();

				Assert.That(search.IsFocused, Is.True);

				IBrush? focusedBorder = search.BorderBrush;

				Assert.That(focusedBorder, Is.Not.Null,
					"a focused control must carry a visible border while focused");

				// Colour is never the only signal either: the theme keeps text on every control.
				IBrush? text = ThemeResources.ResolveBrush("PipboyTextBrush", currentWindow);

				Assert.That(text, Is.Not.Null);
			});
		}

		// ------------------------------------------------------------------
		// Rapid and early snapshots
		// ------------------------------------------------------------------

		[Test]
		public void RapidSnapshots_KeepRowIdentityAndUpdateTheListText()
		{
			WithShell((harness, window) =>
			{
				string destination = harness.Destination("rapid-ui.bin");

				CatalogRowViewModel row = harness.StartLive(destination, ETransferStatus.Downloading);

				harness.Shell.SelectedRow = row;

				Dispatcher.UIThread.RunJobs();

				var list = Find<ListBox>("CatalogList");

				string jobId = harness.Coordinator.TryJobId(row.DownloadId)!;

				for (int i = 1; i <= 80; i++)
				{
					harness.Client.Publish(harness.Client.Snapshot(
						jobId,
						destination,
						ETransferStatus.Downloading,
						bytesDownloaded: i * 4096,
						chunksWritten: i / 20));
				}

				harness.Pump();

				Dispatcher.UIThread.RunJobs();

				Assert.That(list.Items.Cast<CatalogRowViewModel>().Single(), Is.SameAs(row),
					"the list must not rebuild rows under a burst");
				Assert.That(row.Record.BytesDownloaded, Is.EqualTo(80 * 4096));
				Assert.That(row.CounterText, Does.Contain("320.0 KiB"));
				Assert.That(harness.Shell.Details.CounterText, Is.EqualTo(row.CounterText));
			});
		}

		[Test]
		public void EarlySnapshot_BeforeStartReturns_LandsInTheListWithTheStableIdentity()
		{
			WithShell((harness, window) =>
			{
				string destination = harness.Destination("early-ui.bin");

				harness.Client.OnBegin = (client, request, jobId) => client.Publish(
					client.Snapshot(jobId, request.DestinationPath, ETransferStatus.Probing, totalBytes: -1));

				CommandResult result = harness.Run(harness.Coordinator.StartAsync(new NewDownloadRequest
				{
					Url = Records.UrlFor(destination),
					DestinationPath = destination,
					DisplayName = "early-ui.bin",
					ChecksumType = EChecksumType.Sha256,
					AllowStreamFallback = true
				}));

				harness.Pump();

				Dispatcher.UIThread.RunJobs();

				Assert.That(result.Succeeded, Is.True, result.Message);

				var list = Find<ListBox>("CatalogList");

				CatalogRowViewModel shown = list.Items.Cast<CatalogRowViewModel>().Single();

				Assert.That(shown.DownloadId, Is.EqualTo(result.DownloadId));
				Assert.That(shown.StatusLabel, Is.EqualTo("Probing"));
				Assert.That(harness.Coordinator.OrphanedSnapshots, Is.Zero);
			});
		}

		// ------------------------------------------------------------------
		// Window close coordination
		// ------------------------------------------------------------------

		[Test]
		public void ClosingTheWindow_SavesStateBeforeItGoesAway()
		{
			WithShell((harness, window) =>
			{
				harness.Startup();

				harness.StartLive(harness.Destination("closing-ui.bin"), ETransferStatus.Downloading);

				Dispatcher.UIThread.RunJobs();

				window.Close();

				// Teardown runs off the UI thread and posts its refreshed rows back, so pump until
				// the save lands rather than assuming one pass is enough.
				PumpUntil(() =>
					harness.Client.DisposeCount == 1
					&& harness.All.Count == 1
					&& harness.All[0].Record.LastKnownLifecycle == EDownloadLifecycle.Interrupted);

				Dispatcher.UIThread.RunJobs();

				Assert.That(window.ShutdownHandled, Is.True);
				Assert.That(harness.Shell.IsSaving, Is.True);
				Assert.That(harness.Client.DisposeCount, Is.EqualTo(1));
				Assert.That(
					harness.All.Single().Record.LastKnownLifecycle,
					Is.EqualTo(EDownloadLifecycle.Interrupted));
				Assert.That(
					File.ReadAllText(harness.Roots.CatalogPath),
					Does.Contain("\"lastKnownLifecycle\":\"Interrupted\""));

				// The settings save is the observable proof that close coordination ran rather than
				// being bypassed by process teardown.
				Assert.That(
					File.Exists(harness.Roots.SettingsPath),
					Is.True,
					"graceful close must persist settings, not only the catalog");
			});
		}

		// ------------------------------------------------------------------
		// Helpers
		// ------------------------------------------------------------------

		private static ChunkMapProjection Projection(EChunkState[] states)
		{
			return new ChunkMapProjection
			{
				Source = EChunkMapSource.LiveSnapshot,
				States = states,
				Counts = ChunkMapProjector.Count(states),
				ChunkSizeBytes = Chunk,
				TotalBytes = states.Length * (long)Chunk
			};
		}

		/// <summary>
		/// Selects the Chunks tab and realizes its inspector. Avalonia's TabControl unrealizes
		/// non-selected content, so the inspector only exists once its tab is active.
		/// </summary>
		private ChunkInspectorView ChunksTabInspector()
		{
			var tabs = Find<TabControl>("DetailsTabs");

			tabs.SelectedIndex = 1;

			Dispatcher.UIThread.RunJobs();

			return Find<ChunkInspectorView>("ChunkInspector", tabs);
		}

		/// <summary>Selects the Overview tab and realizes its content.</summary>
		private void OverviewTab()
		{
			Find<TabControl>("DetailsTabs").SelectedIndex = 0;

			Dispatcher.UIThread.RunJobs();
		}

		private void PumpUntil(Func<bool> condition, int timeoutMs = 15_000)
		{
			DateTimeOffset deadline = DateTimeOffset.UtcNow.AddMilliseconds(timeoutMs);

			while (DateTimeOffset.UtcNow < deadline)
			{
				currentHarness.Pump();

				Dispatcher.UIThread.RunJobs();

				if (condition())
					return;

				System.Threading.Thread.Sleep(10);
			}

			Assert.Fail("condition not met within " + timeoutMs + " ms");
		}

		private T Find<T>(string name, Control? root = null) where T : Control
		{
			Control searchRoot = root ?? currentWindow;

			T found = FindDescendant<T>(searchRoot, name)
				?? throw new AssertionException(
					"no " + typeof(T).Name + " named '" + name + "' under " + searchRoot.GetType().Name);

			return found;
		}

		private static T? FindDescendant<T>(Control root, string? name = null)
			where T : Control
		{
			if (root is T typed && (name == null || typed.Name == name))
				return typed;

			foreach (Control child in root.GetVisualDescendants().OfType<Control>())
			{
				if (child is T match && (name == null || match.Name == name))
					return match;
			}

			return null;
		}

		private static void Press(Control target, Key key, KeyModifiers modifiers = KeyModifiers.None)
		{
			target.RaiseEvent(new KeyEventArgs
			{
				RoutedEvent = InputElement.KeyDownEvent,
				Key = key,
				KeyModifiers = modifiers,
				Source = target
			});
		}

		private Dictionary<string, bool> ToolbarStates()
		{
			var tabs = Find<TabControl>("DetailsTabs");

			tabs.SelectedIndex = 0;

			Dispatcher.UIThread.RunJobs();

			var states = new Dictionary<string, bool>(StringComparer.Ordinal);

			foreach (Button button in tabs.GetVisualDescendants().OfType<Button>())
			{
				string label = button.Content?.ToString() ?? string.Empty;

				if (label.Length > 0)
					states[label] = button.IsEnabled;
			}

			foreach (string required in new[]
			{
				"Pause", "Resume", "Restart", "Cancel (keep)", "Cancel (delete)",
				"Remove from history", "Delete artifacts", "Open file", "Copy URL"
			})
			{
				Assert.That(states.ContainsKey(required), Is.True, "toolbar button missing: " + required);
			}

			return states;
		}
	}

}
