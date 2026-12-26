using WaveStudio.Core.Commands;
using Xunit;

namespace WaveStudio.Tests.Core;

public sealed class CommandHistoryTests
{
    [Fact]
    public void CommandHistory_ExecutesUndoesRedoesAndClearsRedoOnNewAction()
    {
        var history = new CommandHistory();
        int stateChangedCount = 0;
        history.StateChanged += (_, _) => stateChangedCount++;

        int value = 0;
        var addFive = new DelegateCommand("Add 5", () => value += 5, () => value -= 5);
        var multiplyTwo = new DelegateCommand("Multiply 2", () => value *= 2, () => value /= 2);

        history.Execute(addFive);
        Assert.Equal(5, value);
        Assert.True(history.CanUndo);
        Assert.False(history.CanRedo);
        Assert.Equal("Add 5", history.UndoDescription);
        Assert.Null(history.RedoDescription);

        history.Execute(multiplyTwo);
        Assert.Equal(10, value);
        Assert.Equal("Multiply 2", history.UndoDescription);

        Assert.True(history.Undo());
        Assert.Equal(5, value);
        Assert.True(history.CanRedo);
        Assert.Equal("Multiply 2", history.RedoDescription);
        Assert.Equal("Add 5", history.UndoDescription);

        Assert.True(history.Redo());
        Assert.Equal(10, value);
        Assert.False(history.CanRedo);

        Assert.True(history.Undo());
        Assert.Equal(5, value);

        // Executing a new command clears redo stack.
        history.Execute(new DelegateCommand("Add 1", () => value += 1, () => value -= 1));
        Assert.Equal(6, value);
        Assert.False(history.CanRedo);
        Assert.Null(history.RedoDescription);
        Assert.True(stateChangedCount >= 5);
    }

    [Fact]
    public void CompositeCommand_AppliesAtomicallyAndUndoesInReverseOrder()
    {
        var log = new List<string>();
        var composite = new CompositeCommand(
            "Replace Project Audio",
            [
                new DelegateCommand("Step 1", () => log.Add("do-1"), () => log.Add("undo-1")),
                new DelegateCommand("Step 2", () => log.Add("do-2"), () => log.Add("undo-2")),
                new DelegateCommand("Step 3", () => log.Add("do-3"), () => log.Add("undo-3"))
            ]);

        var history = new CommandHistory();
        history.Execute(composite);
        Assert.Equal(["do-1", "do-2", "do-3"], log);
        Assert.Equal("Replace Project Audio", history.UndoDescription);

        history.Undo();
        Assert.Equal(["do-1", "do-2", "do-3", "undo-3", "undo-2", "undo-1"], log);
    }

    [Fact]
    public void CompositeCommand_RollsBackOnPartialFailure()
    {
        var log = new List<string>();
        var failing = new CompositeCommand(
            "Failing Batch",
            [
                new DelegateCommand("Step 1", () => log.Add("do-1"), () => log.Add("undo-1")),
                new DelegateCommand("Step 2", () => throw new InvalidOperationException("boom"), () => log.Add("undo-2"))
            ]);

        var history = new CommandHistory();
        Assert.Throws<InvalidOperationException>(() => history.Execute(failing));
        Assert.Equal(["do-1", "undo-1"], log);
        Assert.False(history.CanUndo);
    }

    private sealed class DelegateCommand(string description, Action execute, Action undo) : IUndoableCommand
    {
        public string Description { get; } = description;
        public void Execute() => execute();
        public void Undo() => undo();
    }
}
