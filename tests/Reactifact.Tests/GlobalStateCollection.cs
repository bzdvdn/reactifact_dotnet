using Xunit;

// Tests that touch process-wide state (environment variables, Console, or
// Activity/Meter listeners) run in a non-parallel collection; every other test
// class runs in parallel with the default collection behavior.
[CollectionDefinition("GlobalState", DisableParallelization = true)]
public sealed class GlobalStateCollection;
