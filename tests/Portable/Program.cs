using System;
using TitanWorlds.ValidationTests;

int passed = 0;
P4PairingTests.Register(Run);
P4ModelTests.Register(Run);
Console.WriteLine($"{passed} portable regression tests passed.");

void Run(string name, Action test)
{
    test();
    Console.WriteLine($"PASS {name}");
    passed++;
}
