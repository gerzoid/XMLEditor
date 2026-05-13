using System;
using System.Collections.Generic;

namespace XmlEditor.Core.Editing;

public sealed class EditCommandManager
{
    private readonly Stack<IEditCommand> _undo = new();
    private readonly Stack<IEditCommand> _redo = new();

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public bool IsDirty { get; private set; }

    public event Action? Changed;

    public void Execute(IEditCommand command)
    {
        command.Apply();
        _undo.Push(command);
        _redo.Clear();
        IsDirty = true;
        Changed?.Invoke();
    }

    public void Undo()
    {
        if (_undo.Count == 0) return;
        var c = _undo.Pop();
        c.Undo();
        _redo.Push(c);
        IsDirty = _undo.Count > 0;
        Changed?.Invoke();
    }

    public void Redo()
    {
        if (_redo.Count == 0) return;
        var c = _redo.Pop();
        c.Apply();
        _undo.Push(c);
        IsDirty = true;
        Changed?.Invoke();
    }

    public void MarkSaved()
    {
        IsDirty = false;
        Changed?.Invoke();
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
        IsDirty = false;
        Changed?.Invoke();
    }
}
