namespace SpaceBattle2026.Core;

internal sealed class MacroCommand : ICommand
{
    private readonly Overlay overlay;
    private readonly ICommand[] steps;

    public MacroCommand(IGameItem item, Func<IGameItem, ICommand[]> compose)
    {
        overlay = new Overlay(item);
        steps = compose(overlay);
    }

    public void Execute()
    {
        try
        {
            foreach (var step in steps)
                step.Execute();

            overlay.Flush();
        }
        catch
        {
            overlay.Reset();
            throw;
        }
    }

    private sealed class Overlay(IGameItem origin) : IGameItem
    {
        private readonly Dictionary<string, object> staged = new(StringComparer.Ordinal);

        public object GetValue(string key) =>
            staged.TryGetValue(key, out var value) ? value : origin.GetValue(key);

        public void SetValue(string key, object value) => staged[key] = value;

        public void Flush()
        {
            foreach (var (key, value) in staged)
                origin.SetValue(key, value);

            staged.Clear();
        }

        public void Reset() => staged.Clear();
    }
}
