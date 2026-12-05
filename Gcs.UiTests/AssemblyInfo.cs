using Xunit;

// WPF and UI Automation are desktop-global; running the construction smoke and the
// launch/click test concurrently makes both flaky.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
