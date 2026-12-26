namespace WaveStudio.Core.Commands;

public sealed class CompositeCommand : IUndoableCommand
{
    private readonly IReadOnlyList<IUndoableCommand> _commands;

    public CompositeCommand(string description, IReadOnlyList<IUndoableCommand> commands)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(commands);

        Description = description;
        _commands = commands.ToArray();
    }

    public string Description { get; }

    public int Count => _commands.Count;

    public void Execute()
    {
        int executedCount = 0;
        try
        {
            for (int i = 0; i < _commands.Count; i++)
            {
                _commands[i].Execute();
                executedCount++;
            }
        }
        catch
        {
            for (int i = executedCount - 1; i >= 0; i--)
            {
                _commands[i].Undo();
            }

            throw;
        }
    }

    public void Undo()
    {
        for (int i = _commands.Count - 1; i >= 0; i--)
        {
            _commands[i].Undo();
        }
    }
}
