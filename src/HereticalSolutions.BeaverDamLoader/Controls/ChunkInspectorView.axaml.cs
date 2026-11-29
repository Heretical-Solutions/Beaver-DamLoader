using System;
using System.Collections.Generic;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

using HereticalSolutions.BeaverDamLoader.ViewModels;
using HereticalSolutions.Networking.FileTransfer;

namespace HereticalSolutions.BeaverDamLoader.Controls
{
	/// <summary>
	/// The full chunk inspector: the mandatory cube grid, a colour-plus-text legend, the hover and
	/// focus read-out, and the virtualized exact chunk list with a state filter (design 7.3).
	/// </summary>
	public partial class ChunkInspectorView : UserControl
	{
		/// <summary>Creates the inspector.</summary>
		public ChunkInspectorView()
		{
			InitializeComponent();

			BuildLegend();

			BuildStateFilter();

			Cubes.CellDescriptionChanged += (_, description) => CellReadout.Text = description;

			// The exact list and its count bind to the view model, so they only need the read-out
			// refreshed when the data context changes.
			DataContextChanged += (_, _) => CellReadout.Text = Cubes.CurrentDescription;
		}

		/// <summary>The cube control, for tests and the compact overview.</summary>
		public ChunkCubeMap CubesControl => Cubes;

		/// <summary>The exact list, for tests.</summary>
		public ListBox ExactListControl => ExactList;

		/// <summary>The state filter, for tests.</summary>
		public ComboBox StateFilterControl => StateFilter;

		private void BuildLegend()
		{
			LegendGrid.Children.Clear();

			foreach (EChunkState state in ChunkBucket.Priority)
			{
				var cell = new StackPanel
				{
					Orientation = Orientation.Horizontal,
					Spacing = 6
				};

				cell.Children.Add(new Border
				{
					Width = 12,
					Height = 12,
					VerticalAlignment = VerticalAlignment.Center,
					BorderBrush = Brushes.Black,
					BorderThickness = new Thickness(1),
					Background = BrushFor(state)
				});

				cell.Children.Add(new TextBlock
				{
					Text = ChunkBucket.StateLabel(state),
					FontSize = 11,
					VerticalAlignment = VerticalAlignment.Center
				});

				LegendGrid.Children.Add(cell);
			}
		}

		private void BuildStateFilter()
		{
			var options = new List<StateOption>
			{
				new StateOption(null, "All states")
			};

			foreach (EChunkState state in ChunkBucket.Priority)
				options.Add(new StateOption(state, ChunkBucket.StateLabel(state)));

			StateFilter.ItemsSource = options;

			StateFilter.SelectedItem = options[0];

			StateFilter.SelectionChanged += (_, _) =>
			{
				if (StateFilter.SelectedItem is StateOption option
					&& DataContext is DetailsViewModel details)
				{
					details.ChunkStateFilter = option.Value;
				}
			};
		}

		private IBrush? BrushFor(EChunkState state)
		{
			return Services.ThemeResources.ResolveBrush(ChunkCubeLayout.ResourceKeyFor(state), this);
		}

		/// <summary>A labelled filter choice, so the ComboBox shows words rather than enum names.</summary>
		private sealed class StateOption
		{
			public StateOption(EChunkState? value, string label)
			{
				Value = value;
				Label = label;
			}

			public EChunkState? Value { get; }

			public string Label { get; }

			public override string ToString() => Label;
		}
	}
}
