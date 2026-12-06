using System.Reflection;

var stateType = Assembly.GetExecutingAssembly().GetType("Corion.Shell.TabPresentationState");
if (stateType is null)
{
    Console.Error.WriteLine("FAIL: presentation state exists: Corion.Shell.TabPresentationState is missing.");
    return 1;
}

var tests = new (string Name, Action Run)[]
{
    ("completion before Begin cannot reveal a document", () =>
    {
        var state = new State(stateType);
        Equal<string?>(null, state.DocumentId, "Initial document");
        Equal(false, state.TryComplete(state.Version, "unsolicited-document"), "Unsolicited completion");
        Equal<string?>(null, state.DocumentId, "Document after unsolicited completion");
    }),
    ("Begin creates a waiting navigation generation", () =>
    {
        var state = new State(stateType);
        var initialVersion = state.Version;
        var version = state.Begin("corion://start");
        Equal(initialVersion + 1, version, "Returned generation");
        Equal(version, state.Version, "Stored generation");
        Equal("corion://start", state.ExpectedAddress, "Expected address");
        Equal(true, state.IsWaiting, "Waiting for current document");
        Equal<string?>(null, state.DocumentId, "Document before completion");
    }),
    ("one-character document ID completes the current generation", () =>
    {
        var state = new State(stateType);
        var version = state.Begin("corion://start");
        Equal(true, state.TryComplete(version, "d"), "Current completion accepted");
        Equal(false, state.IsWaiting, "Waiting ended");
        Equal("d", state.DocumentId, "Completed document");
        Equal(version, state.Version, "Completion preserves generation");
        Equal("corion://start", state.ExpectedAddress, "Completion preserves address");
    }),
    ("80-character document ID is accepted", () =>
    {
        var state = new State(stateType);
        var version = state.Begin("corion://start");
        var documentId = new string('d', 80);
        Equal(true, state.TryComplete(version, documentId), "Maximum valid ID accepted");
        Equal(documentId, state.DocumentId, "Maximum valid ID stored");
        Equal(false, state.IsWaiting, "Waiting ended");
    }),
    ("completion from a previous generation keeps the current document hidden", () =>
    {
        var state = new State(stateType);
        var oldVersion = state.Begin("corion://start");
        var currentVersion = state.Begin("corion://settings");
        Equal(oldVersion + 1, currentVersion, "Next generation");
        Equal(false, state.TryComplete(oldVersion, "old-document"), "Stale completion rejected");
        Equal(true, state.IsWaiting, "Current generation still waiting");
        Equal<string?>(null, state.DocumentId, "Stale document never revealed");
        Equal("corion://settings", state.ExpectedAddress, "Current expected address preserved");
    }),
    ("completion from a future generation is rejected", () =>
    {
        var state = new State(stateType);
        var version = state.Begin("corion://start");
        Equal(false, state.TryComplete(version + 1, "future-document"), "Future completion rejected");
        Equal(true, state.IsWaiting, "Current generation still waiting");
        Equal<string?>(null, state.DocumentId, "Future document never revealed");
    }),
    ("duplicate completion cannot replace the revealed document", () =>
    {
        var state = new State(stateType);
        var version = state.Begin("corion://start");
        Equal(true, state.TryComplete(version, "first-document"), "First completion accepted");
        Equal(false, state.TryComplete(version, "replacement-document"), "Duplicate completion rejected");
        Equal("first-document", state.DocumentId, "Original document preserved");
        Equal(false, state.IsWaiting, "Completed generation stays complete");
    }),
    ("empty document ID keeps the generation waiting", () =>
    {
        var state = new State(stateType);
        var version = state.Begin("corion://start");
        Equal(false, state.TryComplete(version, ""), "Empty ID rejected");
        Equal(true, state.IsWaiting, "Still waiting after invalid ID");
        Equal<string?>(null, state.DocumentId, "Invalid ID never revealed");
        Equal(true, state.TryComplete(version, "valid-document"), "Valid retry remains possible");
    }),
    ("81-character document ID keeps the generation waiting", () =>
    {
        var state = new State(stateType);
        var version = state.Begin("corion://start");
        Equal(false, state.TryComplete(version, new string('d', 81)), "Oversized ID rejected");
        Equal(true, state.IsWaiting, "Still waiting after oversized ID");
        Equal<string?>(null, state.DocumentId, "Oversized ID never revealed");
        Equal(true, state.TryComplete(version, "valid-document"), "Valid retry remains possible");
    }),
    ("Begin hides the previous completed document", () =>
    {
        var state = new State(stateType);
        var oldVersion = state.Begin("corion://start");
        Equal(true, state.TryComplete(oldVersion, "previous-document"), "Previous document completed");
        var version = state.Begin("corion://settings");
        Equal(oldVersion + 1, version, "Next generation");
        Equal(true, state.IsWaiting, "Next generation waiting");
        Equal<string?>(null, state.DocumentId, "Previous document hidden");
        Equal("corion://settings", state.ExpectedAddress, "Next expected address");
    }),
};

var failed = 0;
foreach (var (name, run) in tests)
{
    try
    {
        run();
        Console.WriteLine($"PASS: {name}");
    }
    catch (Exception exception)
    {
        failed++;
        var failure = exception is TargetInvocationException { InnerException: not null }
            ? exception.InnerException
            : exception;
        Console.Error.WriteLine($"FAIL: {name}: {failure.Message}");
    }
}
Console.WriteLine($"{tests.Length - failed}/{tests.Length} presentation regression checks passed.");
return failed == 0 ? 0 : 1;

static void Equal<T>(T expected, T actual, string description)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new InvalidOperationException($"{description}: expected '{expected}', received '{actual}'.");
}

// This adapter only invokes the production class linked into this assembly.
// Reflection lets the initial run report the missing feature as a test failure.
sealed class State(Type type)
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private readonly object instance = Activator.CreateInstance(type, nonPublic: true)
        ?? throw new InvalidOperationException("Could not construct TabPresentationState.");

    public int Version => Get<int>(nameof(Version));
    public string ExpectedAddress => Get<string>(nameof(ExpectedAddress));
    public bool IsWaiting => Get<bool>(nameof(IsWaiting));
    public string? DocumentId => Get<string?>(nameof(DocumentId));

    public int Begin(string address) => Invoke<int>(nameof(Begin), address);
    public bool TryComplete(int version, string documentId) => Invoke<bool>(nameof(TryComplete), version, documentId);

    private T Get<T>(string name)
    {
        var property = type.GetProperty(name, Members)
            ?? throw new InvalidOperationException($"Missing production property {name}.");
        return (T)property.GetValue(instance)!;
    }

    private T Invoke<T>(string name, params object[] arguments)
    {
        var method = type.GetMethod(name, Members)
            ?? throw new InvalidOperationException($"Missing production method {name}.");
        return (T)method.Invoke(instance, arguments)!;
    }
}
