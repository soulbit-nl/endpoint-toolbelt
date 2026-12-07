using Xunit;

namespace EndpointToolbelt.Tests;

/// <summary>
/// A test collection that never runs beside another. Every window test runs on one shared window
/// thread; a class that measures how long that thread is busy belongs here, so no test of another
/// class runs there during its measurement.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class WindowThreadAlone
{
    /// <summary>The collection's name, as the test classes refer to it.</summary>
    public const string Name = "The window thread alone";
}
