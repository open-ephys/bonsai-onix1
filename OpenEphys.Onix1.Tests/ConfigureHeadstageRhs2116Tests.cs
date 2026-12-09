using System;
using System.Reactive.Linq;
using Xunit;

namespace OpenEphys.Onix1.Tests
{
    // The Rhs2116 headstage determines the addresses of the Rhs2116 devices that its pair and its trigger use
    public class ConfigureHeadstageRhs2116Tests
    {
        static readonly uint PortBOffset = (uint)PortName.PortB << 8;

        [Fact]
        public void Process_PairAssignedToHeadstage_UsesDevicesOnHeadstagePort()
        {
            var headstage = new ConfigureHeadstageRhs2116 { Port = PortName.PortB };
            var pair = new ConfigureRhs2116Pair();
            headstage.Rhs2116Pair = pair;

            headstage.Process(Observable.Never<OnixContextTask>());

            Assert.Equal(PortBOffset + 0, pair.Rhs2116AAddress);
            Assert.Equal(PortBOffset + 1, pair.Rhs2116BAddress);
        }

        [Fact]
        public void Process_TriggerAssignedToHeadstage_TriggersDevicesOnHeadstagePort()
        {
            var headstage = new ConfigureHeadstageRhs2116 { Port = PortName.PortB };
            var trigger = new ConfigureRhs2116Trigger();
            headstage.StimulusTrigger = trigger;

            headstage.Process(Observable.Never<OnixContextTask>());

            Assert.Equal(PortBOffset + 0, trigger.Rhs2116AAddress);
            Assert.Equal(PortBOffset + 1, trigger.Rhs2116BAddress);
        }

        // Bonsai's toolbox lists only operators with a public parameterless constructor
        [Theory]
        [InlineData(typeof(ConfigureRhs2116Pair))]
        [InlineData(typeof(ConfigureRhs2116Trigger))]
        public void GetConstructor_HeadstageComponent_HasNoPublicParameterlessConstructor(Type type)
        {
            Assert.Null(type.GetConstructor(Type.EmptyTypes));
        }

        [Fact]
        public void Process_PairOnItsOwn_Throws()
        {
            var pair = new ConfigureRhs2116Pair { DeviceName = "Pair", DeviceAddress = 0x200 };
            Assert.Throws<InvalidOperationException>(() => pair.Process(Observable.Never<ContextTask>()));
        }

        [Fact]
        public void Process_TriggerOnItsOwn_Throws()
        {
            var trigger = new ConfigureRhs2116Trigger { DeviceName = "Trigger", DeviceAddress = 0x202 };
            Assert.Throws<InvalidOperationException>(() => trigger.Process(Observable.Never<ContextTask>()));
        }
    }
}
