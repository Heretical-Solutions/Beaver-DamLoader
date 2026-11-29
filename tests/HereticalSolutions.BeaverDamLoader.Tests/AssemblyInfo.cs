using NUnit.Framework;

// Avalonia's headless test session builds its compositor and render loop on the thread that
// first initialises the application, and Avalonia enforces thread affinity on every UI object.
// When NUnit distributes work items across threads, a later test recreates the isolated
// application on a different thread and the dispatcher's affinity check throws nondeterministically
// (observed as roughly one failure per twenty runs of the Ui category).
//
// Forcing a single-threaded run makes the headless session's UI thread stable for the whole
// assembly, which is what Avalonia.Headless expects. The Ui category is ~30 tests and runs in
// about fifteen seconds, so this costs no meaningful wall time.
[assembly: NonParallelizable]

[assembly: LevelOfParallelism(1)]
