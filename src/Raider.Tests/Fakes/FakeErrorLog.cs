namespace Raider.Tests.Fakes;

/// <summary>
/// Fake implementation of IErrorLog for testing: keeps what it is given.
/// </summary>
public sealed class FakeErrorLog : IErrorLog
{
    public List<CollectedError> Collected { get; } = new();

    public Task CollectAsync(IReadOnlyList<CollectedError> errors, CancellationToken cancellationToken = default)
    {
        Collected.AddRange(errors);
        return Task.CompletedTask;
    }
}
