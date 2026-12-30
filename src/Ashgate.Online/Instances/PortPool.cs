namespace Ashgate.Online.Instances;

/// <summary>The dungeon port range: each port is held by at most one instance until it is given back.</summary>
public sealed class PortPool
{
    private readonly int _first;
    private readonly bool[] _taken;
    private int _next;

    public PortPool(int firstPort, int lastPort)
    {
        if (firstPort < 1 || lastPort > 65535 || firstPort > lastPort)
            throw new ArgumentException($"Port range {firstPort}..{lastPort} is not a range of ports.");
        _first = firstPort;
        _taken = new bool[lastPort - firstPort + 1];
    }

    public int Size => _taken.Length;
    public int InUse { get; private set; }

    /// <summary>
    /// The next free port after the last one handed out (wrapping), now taken; false when every port is in use.
    /// Round robin, so a port given back is reused as late as possible (a stray packet for its old instance finds nobody).
    /// </summary>
    public bool TryTake(out int port)
    {
        for (var n = 0; n < _taken.Length; n++)
        {
            var i = (_next + n) % _taken.Length;
            if (_taken[i]) continue;
            _taken[i] = true;
            InUse++;
            _next = (i + 1) % _taken.Length;
            port = _first + i;
            return true;
        }
        port = 0;
        return false;
    }

    /// <summary>Takes one given port (an adopted instance's); false for a port outside the range or taken already.</summary>
    public bool TryTake(int port)
    {
        if (port < _first || port - _first >= _taken.Length || _taken[port - _first]) return false;
        _taken[port - _first] = true;
        InUse++;
        return true;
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
