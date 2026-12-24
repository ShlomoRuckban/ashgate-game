namespace Ashgate.Online.Instances;

/// <summary>The dungeon port range: each port is held by at most one instance until it is given back.</summary>
public sealed class PortPool
{
    private readonly int _first;
    private readonly bool[] _taken;

    public PortPool(int firstPort, int lastPort)
    {
        if (firstPort < 1 || lastPort > 65535 || firstPort > lastPort)
            throw new ArgumentException($"Port range {firstPort}..{lastPort} is not a range of ports.");
        _first = firstPort;
        _taken = new bool[lastPort - firstPort + 1];
    }

    public int Size => _taken.Length;
    public int InUse { get; private set; }

    /// <summary>The lowest free port, now taken; false when every port is in use.</summary>
    public bool TryTake(out int port)
    {
        for (var i = 0; i < _taken.Length; i++)
        {
            if (_taken[i]) continue;
            _taken[i] = true;
            InUse++;
            port = _first + i;
            return true;
        }
        port = 0;
        return false;
    }

    public bool IsTaken(int port) => port >= _first && port - _first < _taken.Length && _taken[port - _first];

    /// <summary>Gives a taken port back; false for a port outside the range or not taken.</summary>
    public bool Return(int port)
    {
        if (!IsTaken(port)) return false;
        _taken[port - _first] = false;
        InUse--;
        return true;
    }
}
