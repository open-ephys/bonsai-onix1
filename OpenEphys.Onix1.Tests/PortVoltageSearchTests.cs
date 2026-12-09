using System.Linq;
using Xunit;

namespace OpenEphys.Onix1.Tests
{
    public class PortVoltageSearchTests
    {
        // NB: Exposes the protected helpers of ConfigurePortController
        class PortControllerHelpers : ConfigurePortController
        {
            PortControllerHelpers() : base(typeof(PortController)) { }

            public static uint Register(double voltage) => ToPortVoltageRegister(voltage);

            public static double[] Search(double first, double last, double increment) =>
                SearchVoltages(first, last, increment).ToArray();
        }

        // Accumulating the increment used to stop each search a step short of its maximum, because the sum
        // overshot the maximum by a rounding error
        [Theory]
        [InlineData(3.3, 5.5, 0.2, 12)]
        [InlineData(5.0, 7.0, 0.2, 11)]
        [InlineData(4.0, 6.0, 0.1, 21)]
        [InlineData(3.8, 5.4, 0.2, 9)]
        [InlineData(3.3, 4.3, 0.2, 6)]
        public void SearchVoltages_Ascending_IncludesBothEnds(double first, double last, double increment, int count)
        {
            var voltages = PortControllerHelpers.Search(first, last, increment);
            Assert.Equal(count, voltages.Length);
            Assert.Equal(first, voltages.First());
            Assert.Equal(last, voltages.Last());
        }

        // A range that is not a whole number of increments ends at the last step below its maximum
        [Theory]
        [InlineData(3.8, 5.5, 0.2, 5.4)]
        [InlineData(3.3, 4.4, 0.2, 4.3)]
        public void SearchVoltages_PartialStep_StopsBelowLast(double first, double last, double increment, double expected)
        {
            var voltages = PortControllerHelpers.Search(first, last, increment);
            Assert.Equal(expected, voltages.Last());
            Assert.All(voltages, v => Assert.True(v <= last));
        }

        // Headstage 64 ramps down, and used to stop before reaching its minimum
        [Fact]
        public void SearchVoltages_Descending_IncludesBothEnds()
        {
            var voltages = PortControllerHelpers.Search(6.5, 3.3, -0.2);
            Assert.Equal(17, voltages.Length);
            Assert.Equal(6.5, voltages.First());
            Assert.Equal(3.3, voltages.Last());
        }

        // Each search voltage must be written to the register as the tenth of a volt it names
        [Fact]
        public void SearchVoltages_EachStep_WritesNominalTenth()
        {
            var voltages = PortControllerHelpers.Search(4.0, 6.0, 0.1);
            var registers = voltages.Select(PortControllerHelpers.Register);
            Assert.Equal(Enumerable.Range(40, 21).Select(i => (uint)i), registers);
        }

        // Truncation wrote 4.0 + 0.1 + 0.1 (4.199999999999999) as 4.1 V and a requested 5.56 V as 5.5 V, which
        // the property displays as 5.6
        [Theory]
        [InlineData(4.0 + 0.1 + 0.1, 42u)]
        [InlineData(4.6 + 0.8, 54u)]
        [InlineData(5.56, 56u)]
        [InlineData(5.54, 55u)]
        [InlineData(5.5, 55u)]
        [InlineData(0.0, 0u)]
        public void ToPortVoltageRegister_RoundsToNearestTenth(double voltage, uint expected)
        {
            Assert.Equal(expected, PortControllerHelpers.Register(voltage));
        }
    }
}
