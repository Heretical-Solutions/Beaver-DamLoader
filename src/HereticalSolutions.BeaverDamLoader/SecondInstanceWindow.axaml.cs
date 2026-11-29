using System;

using Avalonia.Controls;

namespace HereticalSolutions.BeaverDamLoader
{
	/// <summary>
	/// The controlled second-instance message (spec 5). It states which process owns the catalog
	/// and where the catalog lives, and makes clear that this instance opened nothing.
	/// </summary>
	public partial class SecondInstanceWindow : Window
	{
		/// <summary>Exit code the host returns when another instance owns the catalog.</summary>
		public const int SecondInstanceExitCode = 2;

		/// <summary>Creates the notice with no message, for the runtime loader.</summary>
		public SecondInstanceWindow()
		{
			InitializeComponent();
		}

		/// <summary>Creates the notice.</summary>
		public SecondInstanceWindow(string message)
			: this()
		{
			if (string.IsNullOrWhiteSpace(message))
				throw new ArgumentException("A message is required.", nameof(message));

			MessageText.Text = message;

			OkButton.Click += (_, _) => Close();

			Opened += (_, _) => OkButton.Focus();
		}
	}
}
