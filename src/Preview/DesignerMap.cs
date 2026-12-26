using System;
using System.Collections.Generic;

namespace TitanWorlds.Preview
{
    // Origin stays at the birth system. A bounding sphere keeps every host reachable at any angle.
    internal sealed class DesignerMap
    {
        internal readonly IReadOnlyList<SystemPreview> Systems;
        internal readonly double Radius;
        internal DesignerMap(IReadOnlyList<SystemPreview> systems)
        {
            Systems = systems;
            double radius = 1;
            foreach (SystemPreview star in systems)
                radius = Math.Max(radius, Math.Sqrt(star.X * star.X + star.Y * star.Y + star.Z * star.Z));
            Radius = radius;
        }

        internal (double X, double Y, double Depth) Project(SystemPreview star, double yaw, double tilt)
        {
            double x = star.X * Math.Cos(yaw) + star.Z * Math.Sin(yaw);
            double z = star.Z * Math.Cos(yaw) - star.X * Math.Sin(yaw);
            return (x / Radius, (z * Math.Cos(tilt) + star.Y * Math.Sin(tilt)) / Radius,
                (star.Y * Math.Cos(tilt) - z * Math.Sin(tilt)) / Radius);
        }

        internal int Pick(double x, double y, double radius, double yaw, double tilt, int current)
        {
            var matches = new List<(double Distance, int Id)>();
            foreach (var system in Systems)
            {
                var p = Project(system, yaw, tilt);
                double distance = (x - p.X) * (x - p.X) + (y - p.Y) * (y - p.Y);
                if (distance <= radius * radius) matches.Add((distance, system.StarId));
            }
            if (matches.Count == 0) return 0;
            matches.Sort();
            int index = matches.FindIndex(item => item.Id == current);
            return matches[(index + 1) % matches.Count].Id;
        }
    }
}
