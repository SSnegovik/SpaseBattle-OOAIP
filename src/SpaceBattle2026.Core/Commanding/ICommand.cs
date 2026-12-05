namespace SpaceBattle2026.Core;

public interface ICommand
{
    void Execute();
}

internal sealed class ActionCommand : ICommand
{
    private readonly Action action;

    public ActionCommand(Action action)
    {
        this.action = action;
    }

    public void Execute() => action();
}
