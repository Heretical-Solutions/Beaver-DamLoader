using System;
using System.Linq;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace HereticalSolutions.BeaverDamLoader.Services
{
	/// <summary>
	/// Resolves theme resources for code that cannot use a XAML binding.
	/// </summary>
	/// <remarks>
	/// Two facts measured against Avalonia 12 shape this. A control's own
	/// <c>TryGetResource</c> walk does not descend into application <c>Styles</c>, so Pip-Boy
	/// tokens are reachable only through a <c>DynamicResource</c> binding. Application-level
	/// <c>Resources</c> are likewise not reachable from a detached or newly attached control by
	/// that same walk. Code-drawn visuals therefore resolve explicitly against the application
	/// resource dictionary, falling back to control lookup so a resource redefined on an ancestor
	/// still wins.
	/// </remarks>
	public static class ThemeResources
	{
		/// <summary>Resolves a brush by key, or null when no dictionary provides it.</summary>
		public static IBrush? ResolveBrush(string key, Control? context = null)
		{
			return Resolve<IBrush>(key, context);
		}

		/// <summary>Resolves a typed resource by key, or default when absent.</summary>
		public static T? Resolve<T>(string key, Control? context = null)
			where T : class
		{
			// An ancestor override is the more specific declaration, so it is consulted first.
			if (context != null)
			{
				ThemeVariant? variant = context.ActualThemeVariant;

				if (context.TryGetResource(key, variant, out object? scoped) && scoped is T scopedTyped)
					return scopedTyped;

				if (context.TryGetResource(key, null, out object? scopedAny) && scopedAny is T scopedAnyTyped)
					return scopedAnyTyped;
			}

			Application? app = Application.Current;

			Avalonia.Controls.IResourceDictionary? resources = app?.Resources;

			if (resources != null)
			{
				ThemeVariant? appVariant = app?.RequestedThemeVariant;

				if (resources.TryGetResource(key, appVariant, out object? appValue) && appValue is T appTyped)
					return appTyped;

				if (resources.TryGetResource(key, null, out object? appAny) && appAny is T appAnyTyped)
					return appAnyTyped;
			}

			// Pip-Boy publishes its tokens on its own style resource dictionary, which neither a
			// control walk nor Application.Resources exposes. Code-drawn visuals that want a theme
			// colour therefore consult the style nodes as a last step.
			foreach (object item in app?.Styles ?? Enumerable.Empty<object>())
			{
				if (item is not IResourceProvider provider)
					continue;

				ThemeVariant? variant = context?.ActualThemeVariant;

				if (provider.TryGetResource(key, variant, out object? styleValue) && styleValue is T styleTyped)
					return styleTyped;

				if (provider.TryGetResource(key, null, out object? styleAny) && styleAny is T styleAnyTyped)
					return styleAnyTyped;
			}

			return null;
		}
	}
}
