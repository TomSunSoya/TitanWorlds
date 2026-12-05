using System;

// Test-only counter check for the original FixedUpdate dispatch.
internal sealed class P4NativeTickAudit
{
    long _tick, _playerCalls, _factoryCalls;
    internal P4NativeTickAudit(long initialTick) { _tick = initialTick; }
    internal long NativeTicks { get; private set; }

    internal bool Observe(long tick, long playerCalls, long factoryCalls)
    {
        if (tick == _tick)
        {
            if (playerCalls != _playerCalls || factoryCalls != _factoryCalls)
                throw new InvalidOperationException("Native simulation work ran without its clock increment.");
            return false;
        }
        if (tick != _tick + 1)
            throw new InvalidOperationException("Native simulation clock skipped or rewound a tick.");
        if (playerCalls != _playerCalls + 1 || factoryCalls != _factoryCalls + 1)
            throw new InvalidOperationException("Native simulation omitted or duplicated Player/factory work.");
        _tick = tick;
        _playerCalls = playerCalls;
        _factoryCalls = factoryCalls;
        NativeTicks++;
        return true;
    }
}
