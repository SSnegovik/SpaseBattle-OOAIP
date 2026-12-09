namespace SpaceBattle2026.Core;

public interface ICommand
{
    void Execute();
}

internal sealed class ActionCommand(Action execute) : ICommand
{
    public void Execute() => execute();
}
