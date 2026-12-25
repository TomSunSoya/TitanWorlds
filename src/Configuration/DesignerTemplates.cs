using System;
using System.IO;
using System.Text;
using TitanWorlds.Models;

namespace TitanWorlds.Configuration
{
    internal enum DesignerTemplate { TwinSuns, GiantsCradle }

    // The same complete v14 profiles are readable in the repository and embedded
    // in the plugin. Each visit parses a new draft, independent of other visits.
    internal static class DesignerTemplates
    {
        internal static NewGameSettings Open(DesignerTemplate template)
        {
            string file = template switch
            {
                DesignerTemplate.TwinSuns => "twin-suns.json",
                DesignerTemplate.GiantsCradle => "giants-cradle.json",
                _ => throw new ArgumentOutOfRangeException(nameof(template))
            };
            using var stream = typeof(DesignerTemplates).Assembly.GetManifestResourceStream("TitanWorlds.Templates." + file)
                ?? throw new InvalidDataException("Missing built-in system profile.");
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true));
            return UserProfileJson.Parse(reader.ReadToEnd());
        }
    }
}
