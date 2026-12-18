namespace PDFDock.Services;

/// <summary>
/// Command abstraction for all undoable and redoable document actions.
/// </summary>
public interface IUndoableAction
{
    string Description { get; }
    Task ExecuteAsync();
    Task UndoAsync();
}

/// <summary>
/// Manages Undo and Redo stacks using the Command pattern.
/// </summary>
public interface IUndoRedoService
{
    bool CanUndo { get; }
    bool CanRedo { get; }
    int UndoCount { get; }
    string? NextUndoDescription { get; }
    string? NextRedoDescription { get; }

    event EventHandler? StateChanged;

    Task ExecuteAsync(IUndoableAction action);
    void PushExecuted(IUndoableAction action);
    Task UndoAsync();
    Task RedoAsync();
    void Clear();
}
