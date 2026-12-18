namespace PDFDock.Services;

/// <summary>
/// Thread-safe Undo/Redo command history manager.
/// </summary>
public sealed class UndoRedoService : IUndoRedoService
{
    private readonly Stack<IUndoableAction> _undoStack = new();
    private readonly Stack<IUndoableAction> _redoStack = new();

    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;
    public int UndoCount => _undoStack.Count;

    public string? NextUndoDescription => _undoStack.Count > 0 ? _undoStack.Peek().Description : null;
    public string? NextRedoDescription => _redoStack.Count > 0 ? _redoStack.Peek().Description : null;

    public event EventHandler? StateChanged;

    public async Task ExecuteAsync(IUndoableAction action)
    {
        ArgumentNullException.ThrowIfNull(action);

        await action.ExecuteAsync();
        _undoStack.Push(action);
        _redoStack.Clear();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void PushExecuted(IUndoableAction action)
    {
        ArgumentNullException.ThrowIfNull(action);

        _undoStack.Push(action);
        _redoStack.Clear();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task UndoAsync()
    {
        if (_undoStack.Count == 0)
        {
            return;
        }

        IUndoableAction action = _undoStack.Pop();
        await action.UndoAsync();
        _redoStack.Push(action);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task RedoAsync()
    {
        if (_redoStack.Count == 0)
        {
            return;
        }

        IUndoableAction action = _redoStack.Pop();
        await action.ExecuteAsync();
        _undoStack.Push(action);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        _undoStack.Clear();
        _redoStack.Clear();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }
}
