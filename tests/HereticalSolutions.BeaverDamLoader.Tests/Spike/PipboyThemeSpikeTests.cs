using System;
using System.Collections.Generic;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

using HereticalSolutions.BeaverDamLoader.Tests.Support;

using HereticalSolutions.Networking.FileTransfer;

using NUnit.Framework;

namespace HereticalSolutions.BeaverDamLoader.Tests.Spike
{
	/// <summary>
	/// Phase-0 dependency spike for the UI stack (handoff section 9): prove the approved
	/// Avalonia/Pip-Boy train restores and builds, that <c>PipboyTheme</c> loads as the sole
	/// application theme, that its design tokens are reachable, that the product-owned
	/// semantic resources resolve, and that the shell's real <c>DynamicResource</c> bindings
	/// produce the intended values under the headless platform.
	/// </summary>
	[TestFixture]
	[Category("Ui")]
	public sealed class PipboyThemeSpikeTests
	{
		private static readonly string[] BrushTokens =
		{
			"PipboyBackgroundBrush",
			"PipboySurfaceBrush",
			"PipboySurfaceHighBrush",
			"PipboyTextBrush",
			"PipboyTextDimBrush",
			"PipboyBorderBrush",
			"PipboyBorderFocusBrush",
			"PipboyHoverBrush",
			"PipboyPressedBrush",
			"PipboySelectionBrush",
			"PipboyFocusBrush",
			"PipboyPrimaryBrush",
			"PipboyPrimaryLightBrush",
			"PipboyPrimaryDarkBrush",
			"PipboyDisabledBrush",
			"PipboyErrorBrush",
			"PipboyWarningBrush",
			"PipboySuccessBrush"
		};

		private static readonly string[] CubeTokens =
		{
			"DamLoaderChunkPendingBrush",
			"DamLoaderChunkInFlightBrush",
			"DamLoaderChunkWrittenBrush",
			"DamLoaderChunkFailedBrush",
			"DamLoaderChunkCancelledBrush"
		};

		[Test]
		public void Application_LoadsExactlyOnePipboyThemeStyle()
		{
			HereticalSolutions.BeaverDamLoader.Tests.Support.HeadlessAppHost.Run(() =>
			{
				Application app = Application.Current!;

				Assert.That(app.Styles, Has.Count.EqualTo(1));
				Assert.That(app.Styles[0].GetType().FullName, Is.EqualTo("Pipboy.Avalonia.PipboyTheme"));

				Assert.That(PipboyThemeProbe.GetPipboyTheme(), Is.Not.Null);
			});

		}

		[Test]
		public void EveryPipboyBrushToken_IsExposedByTheTheme()
		{
			HereticalSolutions.BeaverDamLoader.Tests.Support.HeadlessAppHost.Run(() =>
			{
				AssertThemeTokens<IBrush>(BrushTokens);
			});

		}

		[Test]
		public void PipboyTypographyAndGeometryTokens_AreExposedByTheTheme()
		{
			HereticalSolutions.BeaverDamLoader.Tests.Support.HeadlessAppHost.Run(() =>
			{
				AssertThemeTokens<FontFamily>(new[] { "PipboyFontFamily" });

				AssertThemeTokens<double>(new[]
				{
					"PipboyFontSizeXSmall",
					"PipboyFontSizeSmall",
					"PipboyFontSize",
					"PipboyFontSizeLarge"
				});

				AssertThemeTokens<Thickness>(new[]
				{
					"PipboyThicknessNone",
					"PipboyThicknessThin",
					"PipboyThicknessStrong"
				});

				AssertThemeTokens<CornerRadius>(new[]
				{
					"PipboyCornerRadiusNone",
					"PipboyCornerRadiusControl",
					"PipboyCornerRadiusPanel",
					"PipboyCornerRadiusPill"
				});
			});

		}

		/// <summary>
		/// Pipboy.Avalonia 1.1.2 does not ship the <c>PipboyFontFamilyMono</c> token that its
		/// README documents, so the product supplies its own monospace stack. This pins the
		/// discrepancy so a future theme upgrade cannot silently change the intended source.
		/// </summary>
		[Test]
		public void PipboyVersion1_1_2_OmitsMonoFontToken_ProductSuppliesItsOwn()
		{
			HereticalSolutions.BeaverDamLoader.Tests.Support.HeadlessAppHost.Run(() =>
			{
				Assert.That(
					PipboyThemeProbe.TryGetThemeToken("PipboyFontFamilyMono", out _),
					Is.False,
					"Pipboy 1.1.2 unexpectedly exposes PipboyFontFamilyMono; update the product resource note.");

				Assert.That(
					PipboyThemeProbe.TryGetApplicationResource("DamLoaderFontFamilyMono", out object? mono),
					Is.True,
					"The product monospace resource is missing.");

				Assert.That(mono, Is.InstanceOf<FontFamily>());
			});

		}

		[Test]
		public void ProductCubeTokens_ResolveThroughNormalControlLookup()
		{
			HereticalSolutions.BeaverDamLoader.Tests.Support.HeadlessAppHost.Run(() =>
			{
				AssertApplicationResources<IBrush>(CubeTokens);

				// The five cube roles must stay visually distinct, not just present.
				var colors = new HashSet<string>(StringComparer.Ordinal);

				foreach (string key in CubeTokens)
				{
					PipboyThemeProbe.TryGetApplicationResource(key, out object? value);

					var brush = (ISolidColorBrush)value!;

					colors.Add(brush.Color.ToString());
				}

				Assert.That(colors, Has.Count.EqualTo(5), "Chunk cube colours are not all distinct.");
			});

		}

		[Test]
		public void MainWindow_ConstructsShowsAndBindsExactThemeValues()
		{
			HereticalSolutions.BeaverDamLoader.Tests.Support.HeadlessAppHost.Run(() =>
			{
				var window = new MainWindow();

				Assert.That(window.Title, Does.StartWith("Beaver DamLoader"));

				window.Show();

				Dispatcher.UIThread.RunJobs();

				Assert.That(window.IsVisible, Is.True);

				// The shell root is a DockPanel of chrome surfaces. An unresolved DynamicResource
				// leaves the target property unset, so a bound value is the end-to-end proof that the
				// theme reached the real shell rather than a detached probe.
				var root = window.Content as DockPanel;

				Assert.That(root, Is.Not.Null, "Shell root is not the expected DockPanel.");
				Assert.That(root!.Children, Has.Count.EqualTo(4));

				var footer = root.Children[0] as Border;

				Assert.That(footer, Is.Not.Null);
				AssertThemeToken("PipboySurfaceBrush", footer!.Background);

				var header = root.Children[2] as Border;

				Assert.That(header, Is.Not.Null);
				AssertThemeToken("PipboySurfaceBrush", header!.Background);

				var heading = FirstTextBlockIn(header);

				Assert.That(heading, Is.Not.Null, "Shell heading was not found.");
				AssertThemeToken("PipboyPrimaryBrush", heading!.Foreground);
				AssertApplicationToken("DamLoaderFontFamilyMono", heading.FontFamily);

				window.Close();

				Dispatcher.UIThread.RunJobs();
			});

		}

		[Test]
		public void CubePaletteResources_BindForAControlInsideTheRealShell()
		{
			HereticalSolutions.BeaverDamLoader.Tests.Support.HeadlessAppHost.Run(() =>
			{
				var window = new MainWindow();

				window.Show();

				Dispatcher.UIThread.RunJobs();

				// The five cube roles must be reachable from a control attached to the shell, which
				// is exactly how the drawing control resolves them when it renders.
				var probe = new HereticalSolutions.BeaverDamLoader.Controls.ChunkCubeMap();

				window.Content = probe;

				Dispatcher.UIThread.RunJobs();

				foreach (EChunkState state in Enum.GetValues<EChunkState>())
				{
					string key = HereticalSolutions.BeaverDamLoader.Controls.ChunkCubeLayout.ResourceKeyFor(state);

					IBrush? brush = HereticalSolutions.BeaverDamLoader.Services.ThemeResources.ResolveBrush(key, probe);

					Assert.That(brush, Is.Not.Null,
						"cube role '" + key + "' did not resolve for a shell control.");
				}

				window.Close();

				Dispatcher.UIThread.RunJobs();
			});

		}

		private static TextBlock? FirstTextBlockIn(Border? header)
		{
			var grid = header?.Child as Grid;

			var stack = grid?.Children[0] as StackPanel;

			return stack?.Children[0] as TextBlock;
		}


		private static void AssertThemeToken(string key, object? boundValue)
		{
			Assert.That(
				PipboyThemeProbe.TryGetThemeToken(key, out object? token),
				Is.True,
				"Pip-Boy token '" + key + "' is unresolved.");

			Assert.That(boundValue, Is.SameAs(token), "Shell binding did not resolve '" + key + "'.");
		}

		private static void AssertApplicationToken(string key, object? boundValue)
		{
			Assert.That(
				PipboyThemeProbe.TryGetApplicationResource(key, out object? token),
				Is.True,
				"Product resource '" + key + "' is unresolved.");

			Assert.That(boundValue, Is.SameAs(token), "Shell binding did not resolve '" + key + "'.");
		}

		private static void AssertThemeTokens<T>(IEnumerable<string> resourceKeys)
		{
			AssertFailures(PipboyThemeProbe.FindThemeFailures<T>(resourceKeys));
		}

		private static void AssertApplicationResources<T>(IEnumerable<string> resourceKeys)
		{
			AssertFailures(PipboyThemeProbe.FindApplicationFailures<T>(resourceKeys));
		}

		private static void AssertFailures(IReadOnlyList<string> failures)
		{
			if (failures.Count > 0)
			{
				Assert.Fail(
					"Theme resources did not resolve as expected:" + Environment.NewLine +
					string.Join(Environment.NewLine, failures));
			}
		}
	}
}
