using System;
using System.Collections.Generic;

// Room edits are stored in order for the lifetime of the editor.
internal sealed class FurnitureEditHistory
{
    private sealed class Edit
    {
        public Func<bool> Undo;
        public Func<bool> Redo;
    }

    private readonly List<Edit> edits = new List<Edit>();
    private readonly int capacity;
    private int cursor;

    public FurnitureEditHistory(int capacity = 100)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        this.capacity = capacity;
    }

    public void Record(Action undo, Action redo)
    {
        if (undo == null || redo == null) throw new ArgumentNullException();
        RecordTry(() => { undo(); return true; }, () => { redo(); return true; });
    }

    public void RecordTry(Func<bool> undo, Func<bool> redo)
    {
        if (undo == null || redo == null) throw new ArgumentNullException();
        if (cursor < edits.Count) edits.RemoveRange(cursor, edits.Count - cursor);
        edits.Add(new Edit { Undo = undo, Redo = redo });
        if (edits.Count > capacity) edits.RemoveAt(0);
        cursor = edits.Count;
    }

    public bool Undo()
    {
        if (cursor == 0 || !edits[cursor - 1].Undo()) return false;
        cursor--;
        return true;
    }

    public bool Redo()
    {
        if (cursor == edits.Count || !edits[cursor].Redo()) return false;
        cursor++;
        return true;
    }
}
