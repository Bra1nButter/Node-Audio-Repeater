using Xunit;

// Audio hardware and WASAPI device tests share physical endpoints and global timer resolution state.
// Disable parallel test execution to prevent race conditions during device initialization.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
