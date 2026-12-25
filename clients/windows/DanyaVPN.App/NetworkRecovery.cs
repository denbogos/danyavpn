namespace DanyaVPN;

internal sealed class NetworkRecovery
{
    bool _checkAfterChange;
    public bool Restarting { get; private set; }

    public void NetworkChanged(bool available) => _checkAfterChange = available && !Restarting;

    public bool ShouldRestart(bool probeOk)
    {
        bool restart = _checkAfterChange && !Restarting && !probeOk;
        _checkAfterChange = false;
        Restarting = restart;
        return restart;
    }

    public void Reset()
    {
        _checkAfterChange = false;
        Restarting = false;
    }
}
