using Xunit;

// ActivityListener tests observe the shared ReactifactTelemetry source; running
// test classes sequentially keeps those assertions isolated from other flows.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
