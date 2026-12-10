namespace Sikkhaloy.App.Services;

/// <summary>
/// Bridge between the student layout (which owns the sibling list and the child-picker sheet) and pages inside it
/// (the dashboard welcome-card photo). Cascaded by <c>StudentLayout</c>.
/// </summary>
public sealed class StudentChildPicker
{
    private Func<Task>? openHandler;

    /// <summary>True when the signed-in student has at least one sibling, so a photo tap opens the picker.</summary>
    public bool Available { get; private set; }

    /// <summary>Raised when <see cref="Available"/> changes.</summary>
    public event Action? Changed;

    public void SetOpenHandler(Func<Task>? handler) => openHandler = handler;

    public void SetAvailable(bool value)
    {
        if (Available == value)
            return;
        Available = value;
        Changed?.Invoke();
    }

    public Task OpenAsync() => Available && openHandler is not null ? openHandler() : Task.CompletedTask;
}
