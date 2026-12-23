using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace TitanWorlds.Performance
{
    // JsonValue is intended for game settings and stores numbers as doubles.
    // The observer's signed 64-bit check values need a typed integer reader.
    internal static class ExactColdChecks
    {
        [DataContract]
        private sealed class FileData
        {
            [DataMember(Name = "rows", IsRequired = true)]
            public PlanetCheck[] Rows { get; set; }
        }

        [DataContract]
        private sealed class PlanetCheck
        {
            [DataMember(IsRequired = true)] public int PlanetId { get; set; }
            [DataMember(IsRequired = true)] public long TickCheckFingerprint { get; set; }
        }

        internal static Dictionary<int, long> Read(string json)
        {
            var reader = new DataContractJsonSerializer(typeof(FileData));
            using var bytes = new MemoryStream(Encoding.UTF8.GetBytes(json), false);
            var data = reader.ReadObject(bytes) as FileData;
            if (data?.Rows == null || data.Rows.Length == 0) throw new InvalidDataException("Missing saved rows");
            var result = new Dictionary<int, long>();
            foreach (var row in data.Rows)
            {
                if (row == null || row.PlanetId <= 0 || result.ContainsKey(row.PlanetId))
                    throw new InvalidDataException("Invalid or repeated saved planet");
                result.Add(row.PlanetId, row.TickCheckFingerprint);
            }
            return result;
        }
    }
}
