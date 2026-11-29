using System;
using System.Collections.Generic;
using System.Linq;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

using HereticalSolutions.BeaverDamLoader.Models;
using HereticalSolutions.BeaverDamLoader.Services;

using HereticalSolutions.Networking.FileTransfer;

namespace HereticalSolutions.BeaverDamLoader.Controls
{
	/// <summary>One drawn cube: its bounds and the bucket it represents.</summary>
	public readonly struct ChunkCell
	{
		/// <summary>Creates a cell.</summary>
		public ChunkCell(Rect bounds, ChunkBucket bucket)
		{
			Bounds = bounds;
			Bucket = bucket;
		}

		/// <summary>Where the cube is drawn.</summary>
		public Rect Bounds { get; }

		/// <summary>The bucket the cube represents.</summary>
		public ChunkBucket Bucket { get; }
	}

	/// <summary>
	/// The mandatory chunk visualization: a grid of filled cubes drawn by one custom control,
	/// never one UI element per chunk (design 7.3, spec 7). Maps larger than the approved 1024
	/// visible cells are aggregated by <see cref="ChunkCubeLayout"/> into buckets whose
	/// representative state follows the exact priority Failed &gt; InFlight &gt; Cancelled &gt;
	/// Pending &gt; Written, and every cell still reports its own index, byte interval and
	/// per-state counts on hover or focus.
	/// </summary>
	/// <remarks>
	/// Colour is never the only channel: the control also exposes text for the hovered or focused
	/// cell and exact per-state counts, and the legend beside it carries the same five labels. All
	/// pure aggregation lives in <see cref="ChunkCubeLayout"/> so it is unit-testable without
	/// latching the UI dispatcher to a test thread.
	/// </remarks>
	public sealed class ChunkCubeMap : Control
	{
		/// <summary>The chunk projection to draw. Binding this drives the whole control.</summary>
		public static readonly AvaloniaProperty<ChunkMapProjection?> ProjectionProperty =
			AvaloniaProperty.Register<ChunkCubeMap, ChunkMapProjection?>(nameof(Projection));

		/// <summary>True when the map draws as one horizontal strip, for the compact catalog row.</summary>
		public static readonly AvaloniaProperty<bool> IsStripProperty =
			AvaloniaProperty.Register<ChunkCubeMap, bool>(nameof(IsStrip));

		private static readonly Rect EmptyBounds = new Rect(0, 0, 0, 0);

		private IReadOnlyList<ChunkBucket> buckets = Array.Empty<ChunkBucket>();

		private int? hovered;

		private int? focused;

		static ChunkCubeMap()
		{
			ProjectionProperty.Changed.AddClassHandler<ChunkCubeMap>((control, _) =>
				control.Rebuild());

			IsStripProperty.Changed.AddClassHandler<ChunkCubeMap>((control, _) =>
				control.Rebuild());
		}

		/// <summary>Creates the cube map. It is focusable so the grid is navigable by keyboard.</summary>
		public ChunkCubeMap()
		{
			Focusable = true;

			AddHandler(
				GotFocusEvent,
				(_, _) =>
				{
					focused = focused ?? 0;

					InvalidateVisual();

					RaiseDescription();
				});

			AddHandler(
				LostFocusEvent,
				(_, _) =>
				{
					focused = null;

					InvalidateVisual();

					RaiseDescription();
				});
		}

		/// <summary>The chunk projection to draw.</summary>
		public ChunkMapProjection? Projection
		{
			get => (ChunkMapProjection?)GetValue(ProjectionProperty);
			set => SetValue(ProjectionProperty, value);
		}

		/// <summary>Draws as a single-row strip when true, otherwise as a square-ish grid.</summary>
		public bool IsStrip
		{
			get => (bool)(GetValue(IsStripProperty) ?? false);
			set => SetValue(IsStripProperty, value);
		}

		/// <summary>Identifies the cube a pointer is over, for tests and the read-out label.</summary>
		public int? HoveredBucketIndex => hovered;

		/// <summary>Identifies the keyboard-focused cube.</summary>
		public int? FocusedBucketIndex => focused;

		/// <summary>The buckets currently drawn, in visual order.</summary>
		public IReadOnlyList<ChunkBucket> Buckets => buckets;

		/// <summary>Raised when the hovered or focused cell changes.</summary>
		public event EventHandler<string>? CellDescriptionChanged;

		/// <summary>Applies a projection and redraws.</summary>
		public void SetProjection(ChunkMapProjection projection)
		{
			Projection = projection;
		}

		/// <summary>
		/// The cell rectangles this control draws, in visual order, with the semantic role each one
		/// carries. Layout is separated from the drawing API so the mandatory filled-block geometry
		/// is directly assertable, and <see cref="Render"/> consumes exactly this list.
		/// </summary>
		public IReadOnlyList<ChunkCell> ComputeCells()
		{
			if (buckets.Count == 0)
				return Array.Empty<ChunkCell>();

			Size bounds = Bounds.Size;

			double width = bounds.Width > 0
				? bounds.Width
				: (DesiredSize.Width > 0 ? DesiredSize.Width : 0d);

			if (width <= 0)
				return Array.Empty<ChunkCell>();

			double cell = ChunkCubeLayout.CellSize(buckets.Count, width, IsStrip);

			int columns = ChunkCubeLayout.Columns(buckets.Count, width, cell, IsStrip);

			var cells = new List<ChunkCell>(buckets.Count);

			for (int i = 0; i < buckets.Count; i++)
			{
				Rect rect = CellRect(i, columns, cell);

				if (rect == EmptyBounds)
					continue;

				cells.Add(new ChunkCell(rect, buckets[i]));
			}

			return cells;
		}

		/// <inheritdoc/>
		public override void Render(DrawingContext context)
		{
			foreach (ChunkCell cell in ComputeCells())
			{
				IBrush? fill = BrushFor(cell.Bucket.State);

				if (fill == null)
					continue;

				bool highlighted = hovered == cell.Bucket.Index || focused == cell.Bucket.Index;

				// A filled block with a narrow gap and a restrained border: the shape carries the
				// state and the border only separates neighbours.
				context.DrawRectangle(
					fill,
					highlighted
						? new Pen(Brushes.White, 1.0)
						: new Pen(Brushes.Black, 0.35),
					cell.Bounds);
			}
		}

		/// <inheritdoc/>
		protected override Size MeasureOverride(Size availableSize)
		{
			if (buckets.Count == 0)
				return new Size(0, 0);

			double width = double.IsInfinity(availableSize.Width) ? 480d : availableSize.Width;

			double cell = ChunkCubeLayout.CellSize(buckets.Count, width, IsStrip);

			int columns = ChunkCubeLayout.Columns(buckets.Count, width, cell, IsStrip);

			int rows = (buckets.Count + columns - 1) / columns;

			double usedWidth = (columns * cell) + ((columns - 1) * ChunkCubeLayout.CubeGap);

			double usedHeight = (rows * cell) + ((rows - 1) * ChunkCubeLayout.CubeGap);

			return new Size(Math.Min(width, usedWidth), usedHeight);
		}

		/// <inheritdoc/>
		protected override void OnPointerMoved(PointerEventArgs e)
		{
			int? index = ChunkCubeLayoutHitTest(e.GetPosition(this));

			if (index != hovered)
			{
				hovered = index;

				InvalidateVisual();

				RaiseDescription();
			}

			base.OnPointerMoved(e);
		}

		/// <inheritdoc/>
		protected override void OnPointerExited(PointerEventArgs e)
		{
			if (hovered != null)
			{
				hovered = null;

				InvalidateVisual();

				RaiseDescription();
			}

			base.OnPointerExited(e);
		}

		/// <inheritdoc/>
		protected override void OnKeyDown(KeyEventArgs e)
		{
			if (buckets.Count == 0)
				return;

			int current = focused ?? -1;

			int columns = ChunkCubeLayout.Columns(
				buckets.Count,
				Bounds.Width,
				ChunkCubeLayout.CellSize(buckets.Count, Bounds.Width, IsStrip),
				IsStrip);

			int next = e.Key switch
			{
				Key.Left => current - 1,
				Key.Right => current + 1,
				Key.Up => current - columns,
				Key.Down => current + columns,
				Key.Home => 0,
				Key.End => buckets.Count - 1,
				_ => current
			};

			if (next == current)
				return;

			e.Handled = true;

			focused = Math.Clamp(next, 0, buckets.Count - 1);

			InvalidateVisual();

			RaiseDescription();
		}

		/// <summary>
		/// The cell under a point in the control's own coordinates, or null when the point misses
		/// the grid. Exposed so hover behaviour is testable and so a host can attach a tooltip to
		/// the same geometry the renderer uses.
		/// </summary>
		public int? HitTest(Point position) => ChunkCubeLayoutHitTest(position);

		/// <summary>The description for the hovered, else focused, else no cell.</summary>
		public string CurrentDescription
		{
			get
			{
				int? index = hovered ?? focused;

				if (index == null || index < 0 || index >= buckets.Count)
					return buckets.Count == 0 ? "No chunks to show." : "Point at or focus a cube for its range.";

				return buckets[index.Value].Description;
			}
		}

		/// <summary>Exact per-state counts across the whole map.</summary>
		public string TotalCountsText => ChunkBucket.StateCountsText(
			ChunkCubeLayout.TotalCounts(buckets));

		/// <summary>Aggregation note, so folded cells are always stated in text.</summary>
		public string AggregationText => ChunkCubeLayout.DescribeAggregation(
			buckets,
			buckets.Sum(b => b.ChunkCount));

		private void Rebuild()
		{
			buckets = ChunkCubeLayout.BuildBuckets(Projection ?? new ChunkMapProjection());

			hovered = null;

			focused = null;

			InvalidateMeasure();

			InvalidateVisual();

			RaiseDescription();
		}

		private IBrush? BrushFor(EChunkState state)
		{
			return ThemeResources.ResolveBrush(ChunkCubeLayout.ResourceKeyFor(state), this);
		}

		private Rect CellRect(int index, int columns, double cell)
		{
			if (columns <= 0)
				return EmptyBounds;

			int row = index / columns;

			int column = index % columns;

			double x = column * (cell + ChunkCubeLayout.CubeGap);

			double y = row * (cell + ChunkCubeLayout.CubeGap);

			if (x + cell > Bounds.Width + 0.5)
				return EmptyBounds;

			return new Rect(x, y, cell, cell);
		}

		private int? ChunkCubeLayoutHitTest(Point position)
		{
			if (buckets.Count == 0)
				return null;

			double width = Bounds.Width > 0 ? Bounds.Width : DesiredSize.Width;

			if (width <= 0)
				return null;

			// A point outside the control's own bounds is not a cell, and truncation toward
			// zero would otherwise fold negative coordinates onto cell zero.
			if (position.X < 0 || position.Y < 0)
				return null;

			double cell = ChunkCubeLayout.CellSize(buckets.Count, width, IsStrip);

			int columns = ChunkCubeLayout.Columns(buckets.Count, width, cell, IsStrip);

			int column = (int)(position.X / (cell + ChunkCubeLayout.CubeGap));

			int row = (int)(position.Y / (cell + ChunkCubeLayout.CubeGap));

			if (column >= columns || row >= (buckets.Count + columns - 1) / columns)
				return null;

			int index = (row * columns) + column;

			return index < buckets.Count ? index : null;
		}

		private void RaiseDescription()
		{
			CellDescriptionChanged?.Invoke(this, CurrentDescription);
		}
	}
}
