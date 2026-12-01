using System;
using System.IO;
using System.Reflection;
using Newtonsoft.Json;

namespace OpenEphys.Onix1.Tests
{
    /// <summary>
    /// Probe groups read from the probe interface files that the GUI ships with, embedded in the test
    /// assembly by the project file.
    /// </summary>
    static class TestFixtures
    {
        static readonly Assembly Assembly = typeof(TestFixtures).Assembly;

        internal static string LoadJson(string fileName)
        {
            var name = $"OpenEphys.Onix1.Tests.Resources.{fileName}";
            using var stream = Assembly.GetManifestResourceStream(name)
                ?? throw new InvalidOperationException($"Missing embedded resource: {name}");
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        internal static NeuropixelsV1ContactProbeGroup StandardNp1() =>
            JsonConvert.DeserializeObject<NeuropixelsV1ContactProbeGroup>(LoadJson("NP1000.json"));

        internal static NeuropixelsNP1110ProbeGroup UhdSwitchableNp1() =>
            JsonConvert.DeserializeObject<NeuropixelsNP1110ProbeGroup>(LoadJson("NP1110.json"));

        internal static NeuropixelsV2ProbeGroup SingleShankNp2() =>
            JsonConvert.DeserializeObject<NeuropixelsV2ProbeGroup>(LoadJson("NP2003.json"));

        internal static NeuropixelsV2ProbeGroup QuadShankNp2() =>
            JsonConvert.DeserializeObject<NeuropixelsV2ProbeGroup>(LoadJson("NP2013.json"));
    }
}
