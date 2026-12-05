using System;

namespace TitanWorlds.Generation
{
    internal static class CentralDysonEnergy
    {
        internal static int ToLuminosityMilli(float luminosity) =>
            checked((int)Math.Round((double)luminosity * 1000, MidpointRounding.ToEven));

        internal static int ScaleUnit(long vanillaUnit, int luminosityMilli)
        {
            if (vanillaUnit < 0 || luminosityMilli < 0)
                throw new ArgumentOutOfRangeException(nameof(vanillaUnit));
            return checked((int)(vanillaUnit * luminosityMilli / 1000));
        }

    }
}
