namespace SpaceBattle2026.Core;

internal sealed class MacroCommand : ICommand
{
    private readonly BufferedState buffer;
    private readonly ICommand[] commands;

    public MacroCommand(IGameItem item, Func<IGameItem, ICommand[]> createCommands)
    {
        buffer = new BufferedState(item);
        commands = createCommands(buffer);
    }

    public void Execute()
    {
        try
        {
            foreach (var command in commands)
                command.Execute();
        }
        catch
        {
            buffer.Rollback();
            throw;
        }

        buffer.Commit();
    }

    private sealed class BufferedState(IGameItem target) : IGameItem
    {
        private readonly Dictionary<string, object> pending = new(StringComparer.Ordinal);

        public object GetValue(string key) =>
            pending.TryGetValue(key, out var value) ? value : target.GetValue(key);

        public void SetValue(string key, object value) => pending[key] = value;

        public void Commit()
        {
            foreach (var (key, value) in pending)
                target.SetValue(key, value);

            pending.Clear();
        }

        public void Rollback() => pending.Clear();
    }
}
