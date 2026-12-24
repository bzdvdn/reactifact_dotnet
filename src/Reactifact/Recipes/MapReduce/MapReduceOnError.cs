namespace Reactifact;

/// <summary>How the map phase handles an item failure.</summary>
public enum MapReduceOnError
{
    /// <summary>Propagate the first failure and stop the run.</summary>
    FailFast,

    /// <summary>Capture the failure on the <see cref="MapResult"/> and reduce the rest.</summary>
    Collect,
}
