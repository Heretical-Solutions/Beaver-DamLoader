using System;
using System.Collections.Generic;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;

namespace HereticalSolutions.BeaverDamLoader.Tests.Support
{
	/// <summary>
	/// Resolves theme tokens for tests.
	/// </summary>
	/// <remarks>
	/// <c>PipboyTheme</c> publishes its 65 design tokens on its own style resource
	/// dictionary, not in <c>Application.Resources</c>. A control's <c>TryGetResource</c> walk
	/// does not descend into application style nodes, so <c>DynamicResource</c> bindings
	/// resolve while a detached control probe does not. Pip-Boy tokens are therefore read
	/// from the theme node directly; product-owned semantic resources live in
	/// <c>Application.Resources</c> and resolve through normal control lookup.
	/// </remarks>
	public static class PipboyThemeProbe
	{
		/// <summary>Gets the loaded Pip-Boy theme style node, or null when absent.</summary>
		public static Styles? GetPipboyTheme()
		{
			Application? app = Application.Current;

			if (app == null)
				return null;

			foreach (object item in app.Styles)
			{
				if (item != null
					&& item.GetType().FullName?.StartsWith("Pipboy.Avalonia", StringComparison.Ordinal) == true)
				{
					return item as Styles;
				}
			}

			return null;
		}

		/// <summary>Attempts to read a Pip-Boy token from the theme resource dictionary.</summary>
		public static bool TryGetThemeToken(string resourceKey, out object? value)
		{
			value = null;

			Styles? theme = GetPipboyTheme();

			if (theme?.Resources == null)
				return false;

			return theme.Resources.TryGetResource(resourceKey, null, out value);
		}

		/// <summary>
		/// Attempts to read a product-owned semantic resource, which resolves through normal
		/// control lookup because it lives in <c>Application.Resources</c>.
		/// </summary>
		public static bool TryGetApplicationResource(string resourceKey, out object? value)
		{
			value = null;

			Application? app = Application.Current;

			if (app?.Resources == null)
				return false;

			return app.Resources.TryGetResource(resourceKey, null, out value);
		}

		/// <summary>Reads every named Pip-Boy token and returns the failures for aggregate reporting.</summary>
		public static IReadOnlyList<string> FindThemeFailures<T>(IEnumerable<string> resourceKeys)
		{
			return Collect<T>(resourceKeys, TryGetThemeToken, "Pip-Boy theme");
		}

		/// <summary>Reads every named product semantic resource and returns the failures.</summary>
		public static IReadOnlyList<string> FindApplicationFailures<T>(IEnumerable<string> resourceKeys)
		{
			return Collect<T>(resourceKeys, TryGetApplicationResource, "product application");
		}

		private delegate bool TryRead(string key, out object? value);

		private static IReadOnlyList<string> Collect<T>(
			IEnumerable<string> resourceKeys,
			TryRead reader,
			string label)
		{
			var failures = new List<string>();

			foreach (string key in resourceKeys)
			{
				if (!reader(key, out object? value))
				{
					failures.Add(label + " token '" + key + "' is unresolved");
					continue;
				}

				if (!(value is T))
					failures.Add(label + " token '" + key + "' resolved to " + (value?.GetType().Name ?? "null"));
			}

			return failures;
		}
	}
}
