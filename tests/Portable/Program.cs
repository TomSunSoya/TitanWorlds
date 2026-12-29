using System;
using TitanWorlds.Diagnostics;
using TitanWorlds.Models;
using TitanWorlds.Validation;
using TitanWorlds.ValidationTests;

int passed = 0;
SaveHashTests.Register(Run);
P4PairingTests.Register(Run);
P4ModelTests.Register(Run);
StarmapFinderTests.Register(Run);
WideRuleTests.Register(Run);
StarCapacityTests.Register(Run);
SunMappingTests.Register(Run);
Run("portable finder falls back to stellar luminosity for missing or nonpositive Dyson values", LuminosityFallback);
Run("portable layout-4 round-trips all birth sizes and generator stamps", BirthSizes);
Run("portable layout-4 enforces strict versioned birth size fields", BirthSizeFields);
Run("portable JSON keeps canonical R and verifies exact storage numbers", MonoMissDoubleRoundTrip);
Run("JSON checks decoded duplicate names per retained object and keeps input order", JsonMemberNames);
Run("JSON root member limits apply before reading excess values and stay local to the root", JsonRootLimits);
Console.WriteLine($"{passed} portable regression tests passed.");

void Run(string name, Action test)
{
    test();
    Console.WriteLine($"PASS {name}");
    passed++;
}

void LuminosityFallback()
{
    var entries = new[]
    {
        new StarmapFinderEntry { PlanetId = 1, StarLuminosity = 2 },
        new StarmapFinderEntry { PlanetId = 2, StarLuminosity = 3, StarDysonLumino = -1 },
        new StarmapFinderEntry { PlanetId = 3, StarLuminosity = 4, StarDysonLumino = 1 }
    };
    var result = StarmapFinderEngine.FilterAndSort(entries, new StarmapFinderQuery { Sort = StarmapSortMode.LuminosityDesc });
    if (result.Matches[0].PlanetId != 2 || result.Matches[1].PlanetId != 1 || result.Matches[2].PlanetId != 3)
        throw new InvalidOperationException("Unexpected luminosity order for mixed current and fallback entries.");
}

void BirthSizes()
{
    foreach (var layout in new[] { PlanetaryLayout.CreateBirth(), PlanetaryLayout.CreatePeripheral() })
    {
        Check(layout.VersionStamp == PlanetaryLayout.BirthSizeVersion && layout.BirthSizeSteps == 2 &&
            layout.UsesBirthSize && layout.OrderParentSizes && layout.RandomizeAllSizes);
        for (int steps = SizeChoices.MinimumHalfSteps; steps <= SizeChoices.MaximumHalfSteps; steps++)
        {
            layout.BirthSizeSteps = steps;
            string json = layout.ToJson().ToJson();
            var read = PlanetaryLayout.FromJson(JsonValue.Parse(json));
            Check(read.Clone().BirthSizeSteps == steps && read.ToJson().ToJson() == json);
        }
        foreach (bool astro in new[] { false, true })
        {
            string stamp = layout.GeneratorVersion(astro);
            Check(P2Profile.IsBirthSizeGenerator(stamp) && P2Profile.IsOrderedSizeGenerator(stamp) &&
                P2Profile.IsRandomSizeGenerator(stamp) && P2Profile.IsNaturalGenerator(stamp) &&
                P2Profile.IsMultiplierGenerator(stamp) && P2Profile.IsAstrophysicalGenerator(stamp) == astro);
        }
    }
}

void BirthSizeFields()
{
    var layout = PlanetaryLayout.CreateBirth();
    var missing = layout.ToJson();
    missing.Members.RemoveAll(m => m.Key == "birthSizeSteps");
    Reject(() => PlanetaryLayout.FromJson(missing));
    var unknown = layout.ToJson().Add("birthSize", JsonValue.Number(2));
    Reject(() => PlanetaryLayout.FromJson(unknown));
    foreach (int invalid in new[] { 1, 11 })
    {
        layout.BirthSizeSteps = invalid;
        Reject(() => layout.Validate(true, true));
        Reject(() => layout.ToJson());
    }
    for (int version = 1; version <= 3; version++)
    {
        var legacy = PlanetaryLayout.CreatePeripheral(version >= 2, version >= 3, false);
        string legacyJson = legacy.ToJson().ToJson();
        Check(!legacyJson.Contains("birthSizeSteps") && legacy.VersionStamp == "titanworlds-planetary-layout-" + version);
        var restored = PlanetaryLayout.FromJson(JsonValue.Parse(legacyJson));
        Check(!restored.UsesBirthSize && restored.BirthSizeSteps == 2 && restored.ToJson().ToJson() == legacyJson);
        Reject(() => PlanetaryLayout.FromJson(legacy.ToJson().Add("birthSizeSteps", JsonValue.Number(2))));
        restored.BirthSizeSteps = 3;
        Reject(() => restored.Validate(false));
    }
}

void JsonMemberNames()
{
    const string json = "{\"A\":{\"key\":1},\"a\":{\"key\":2},\"last\":[{\"key\":3}]}";
    if (JsonValue.Parse(json).ToJson() != json || JsonValue.ParseShallow(json, 4).Members[1].Key != "a")
        throw new InvalidOperationException("Member order, scope or case changed.");
    const string duplicate = "{\"name\":1,\"n\\u0061me\":2}";
    foreach (Func<JsonValue> parse in new Func<JsonValue>[]
    {
        () => JsonValue.Parse(duplicate), () => JsonValue.ParseShallow(duplicate, 4),
        () => JsonValue.Parse("{\"nested\":" + duplicate + "}")
    })
    {
        try { parse(); }
        catch (FormatException e) when (e.Message == "duplicate JSON member: name") { continue; }
        throw new InvalidOperationException("A duplicate escaped name was accepted.");
    }
}

void JsonRootLimits()
{
    const string atLimit = "{\"one\":{\"a\":1,\"b\":2,\"c\":3},\"two\":2}";
    if (JsonValue.Parse(atLimit, 4, 2).Get("one").Members.Count != 3 ||
        JsonValue.ParseShallow(atLimit, 4, 2).Members.Count != 2 ||
        JsonValue.Parse("{}", 4, 0).Members.Count != 0)
        throw new InvalidOperationException("The root limit changed a valid or nested object.");
    // A malformed excess value must never be visited.
    const string over = "{\"one\":1,\"two\":2,\"three\":";
    foreach (Func<JsonValue> parse in new Func<JsonValue>[]
    {
        () => JsonValue.Parse(over, 4, 2), () => JsonValue.ParseShallow(over, 4, 2)
    })
    {
        try { parse(); }
        catch (JsonValue.RootMemberLimitException) { continue; }
        throw new InvalidOperationException("The parser read past the root budget.");
    }
}

void MonoMissDoubleRoundTrip()
{
    // From PR #13: Mono's "R" can emit 966.80427764625 for bits 0x408E366F291E5C62.
    long bits = 0x408E366F291E5C62;
    double value = BitConverter.Int64BitsToDouble(bits);
    JsonValue node = JsonValue.Number(value);
    var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
    var toStorage = typeof(JsonValue).GetMethod("ToStorageJson", flags);
    if (toStorage == null) throw new InvalidOperationException("Missing JsonValue.ToStorageJson.");
    string storage = (string)toStorage.Invoke(node, new object[] { false });
    double restored = JsonValue.Parse(storage).AsDouble();
    if (BitConverter.DoubleToInt64Bits(restored) != bits)
        throw new InvalidOperationException("ToStorageJson changed double bits: " + storage);
    string canonical = node.ToJson();
    string expectedR = value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
    if (canonical != expectedR)
        throw new InvalidOperationException("ToJson changed canonical R spelling: " + canonical + " vs " + expectedR);
}

void Check(bool value)
{
    if (!value) throw new InvalidOperationException("Unexpected planetary layout or generator metadata.");
}

void Reject(Action action)
{
    try { action(); }
    catch (TitanWorldsGenerationException) { return; }
    throw new InvalidOperationException("Expected strict validation to reject the layout.");
}
