using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Text.RegularExpressions;
using System.Xml.Serialization;
using Xunit;

namespace OpenEphys.Onix1.Tests
{
    // The name and address of each device of a multi-device factory are derived from the factory's Name and Port.
    // Bonsai loads a workflow by assigning each device element of the XML to its property as a new object, so a
    // device's name and address used to be whatever the XML said, or null.
    public class MultiDeviceFactoryTests
    {
        public static IEnumerable<object[]> FactoryTypes =>
            typeof(MultiDeviceFactory<>).Assembly.GetTypes()
                .Where(type => !type.IsAbstract && type.IsPublic && IsMultiDeviceFactory(type))
                .Select(type => new object[] { type });

        static bool IsMultiDeviceFactory(Type type)
        {
            for (var baseType = type.BaseType; baseType != null; baseType = baseType.BaseType)
            {
                if (baseType.IsGenericType && baseType.GetGenericTypeDefinition() == typeof(MultiDeviceFactory<>))
                {
                    return true;
                }
            }

            return false;
        }

        static object Create(Type type)
        {
            var factory = Activator.CreateInstance(type);

            // NB: A port other than the default, so that addresses taken from a device's defaults would be wrong
            type.GetProperty("Port")?.SetValue(factory, PortName.PortB);
            return factory;
        }

        static (string Name, uint? Address)[] GetDevices(object factory) =>
            ((IDeviceFactory)factory).GetDevices()
                .Select(device => (device.DeviceName, (device as IAddressableDevice)?.DeviceAddress))
                .ToArray();

        static string Serialize(object factory)
        {
            var writer = new StringWriter();
            new XmlSerializer(factory.GetType()).Serialize(writer, factory);
            return writer.ToString();
        }

        static object Deserialize(Type type, string xml) =>
            new XmlSerializer(type).Deserialize(new StringReader(xml));

        static string ReplaceElements(string xml, string elementName, string value) =>
            Regex.Replace(xml, $@"<(\w+:)?{elementName}>[^<]*</(\w+:)?{elementName}>",
                value == null ? string.Empty : $"<$1{elementName}>{value}</$1{elementName}>");

        [Theory]
        [MemberData(nameof(FactoryTypes))]
        public void Deserialize_DeviceNamesAndAddressesMissing_DerivesThem(Type type)
        {
            var factory = Create(type);
            var expected = GetDevices(factory);

            var xml = ReplaceElements(Serialize(factory), "DeviceName", null);
            xml = ReplaceElements(xml, "DeviceAddress", null);

            Assert.Equal(expected, GetDevices(Deserialize(type, xml)));
        }

        [Theory]
        [MemberData(nameof(FactoryTypes))]
        public void Deserialize_DeviceNamesAndAddressesEdited_DerivesThem(Type type)
        {
            var factory = Create(type);
            var expected = GetDevices(factory);

            var xml = ReplaceElements(Serialize(factory), "DeviceName", "Edited");
            xml = ReplaceElements(xml, "DeviceAddress", "4095");

            Assert.Equal(expected, GetDevices(Deserialize(type, xml)));
        }

        // The names and addresses are saved, so that a workflow saved with this version still opens with earlier
        // versions, which read them from the workflow
        [Theory]
        [MemberData(nameof(FactoryTypes))]
        public void Serialize_NewFactory_SavesDerivedNamesAndAddresses(Type type)
        {
            var factory = Create(type);
            var xml = Serialize(factory);

            var saved = Regex.Matches(xml,
                    @"<(?:\w+:)?DeviceName>([^<]*)</(?:\w+:)?DeviceName>\s*<(?:\w+:)?DeviceAddress>(\d+)</(?:\w+:)?DeviceAddress>")
                .Cast<Match>()
                .Select(match => (match.Groups[1].Value, (uint?)uint.Parse(match.Groups[2].Value)))
                .ToArray();
            Assert.NotEmpty(saved);
            Assert.All(saved, device => Assert.Contains(device, GetDevices(factory)));
        }

        [Fact]
        public void GetDevices_DeviceAssignedAfterNameAndPort_NamesAndAddressesIt()
        {
            var headstage = new ConfigureHeadstageNeuropixelsV2e { Port = PortName.PortB };
            var probe = new ConfigureNeuropixelsV2PsbDecoder { DeviceName = "Edited", DeviceAddress = 4095 };
            headstage.NeuropixelsV2B = probe;

            ((IDeviceFactory)headstage).GetDevices();

            Assert.Equal("HeadstageNeuropixelsV2e/NeuropixelsV2B", probe.DeviceName);
            Assert.Equal(((uint)PortName.PortB << 8) + 1, probe.DeviceAddress);
        }

        [Fact]
        public void Process_DeviceAssignedAfterNameAndPort_NamesAndAddressesIt()
        {
            var headstage = new ConfigureHeadstageNeuropixelsV2e { Port = PortName.PortB };
            var probe = new ConfigureNeuropixelsV2PsbDecoder { DeviceName = "Edited", DeviceAddress = 4095 };
            headstage.NeuropixelsV2B = probe;

            headstage.Process(Observable.Never<OnixContextTask>());

            Assert.Equal("HeadstageNeuropixelsV2e/NeuropixelsV2B", probe.DeviceName);
            Assert.Equal(((uint)PortName.PortB << 8) + 1, probe.DeviceAddress);
        }
    }
}
