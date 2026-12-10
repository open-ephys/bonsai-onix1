using System.Collections.Generic;
using System.ComponentModel;

namespace OpenEphys.Onix1
{
    /// <summary>
    /// Configures an ONIX breakout board.
    /// </summary>
    /// <remarks>
    /// The ONIX breakout board is a general purpose interface for neural data acquisition. It provides the
    /// following features on the headstage:
    /// <list type="bullet">
    /// <item><description>2x general purpose input ports for headstage, miniscopes, etc.</description></item>
    /// <item><description>12x configurable ±10V analog input/output channels sampled/updated at 100 kHz per
    /// channel.</description></item>
    /// <item><description>8x digital inputs</description></item>
    /// <item><description>8x digital outputs</description></item>
    /// <item><description>Hardware time-stamped buttons for manual event logging</description></item>
    /// <item><description>Indicator LEDs with dark mode for light-sensitive applications.</description></item>
    /// </list>
    /// </remarks>
    [Description("Configures an ONIX breakout board.")]
    public class ConfigureBreakoutBoard : MultiDeviceFactory<OnixContextTask>
    {
        ConfigurePersistentHeartbeat heartbeat = new() { BeatsPerSecond = 100 };
        ConfigureAnalogIO analogIO = new();
        ConfigureDigitalIO digitalIO = new();
        ConfigureOutputClock clockOutput = new();
        ConfigureHarpSyncInput harpInput = new();
        ConfigureMemoryMonitor memoryMonitor = new();

        /// <summary>
        /// Initializes a new instance of the <see cref="ConfigureBreakoutBoard"/> class.
        /// </summary>
        public ConfigureBreakoutBoard()
        {
            UpdateDeviceAddresses();
        }

        /// <summary>
        /// Gets or sets the heartbeat configuration.
        /// </summary>
        /// <remarks>
        /// This heartbeat is always enabled and beats at a minimum of 100 Hz.
        /// </remarks>
        [TypeConverter(typeof(SingleDeviceFactoryConverter))]
        [Description("Specifies the configuration for the heartbeat device in the ONIX breakout board.")]
        [Category(DevicesCategory)]
        public ConfigurePersistentHeartbeat Heartbeat
        {
            get => heartbeat;
            set => SetDevice(ref heartbeat, value);
        }

        /// <summary>
        /// Gets or sets the breakout board's analog IO configuration.
        /// </summary>
        [TypeConverter(typeof(SingleDeviceFactoryConverter))]
        [Description("Specifies the configuration for the analog IO device in the ONIX breakout board.")]
        [Category(DevicesCategory)]
        public ConfigureAnalogIO AnalogIO
        {
            get => analogIO;
            set => SetDevice(ref analogIO, value);
        }

        /// <summary>
        /// Gets or sets the breakout board's digital IO configuration.
        /// </summary>
        [TypeConverter(typeof(SingleDeviceFactoryConverter))]
        [Description("Specifies the configuration for the digital IO device in the ONIX breakout board.")]
        [Category(DevicesCategory)]
        public ConfigureDigitalIO DigitalIO
        {
            get => digitalIO;
            set => SetDevice(ref digitalIO, value);
        }

        /// <summary>
        /// Gets or sets the breakout board's output clock configuration.
        /// </summary>
        [TypeConverter(typeof(SingleDeviceFactoryConverter))]
        [Description("Specifies the configuration for the clock output in the ONIX breakout board.")]
        [Category(DevicesCategory)]
        public ConfigureOutputClock ClockOutput
        {
            get => clockOutput;
            set => SetDevice(ref clockOutput, value);
        }

        /// <summary>
        /// Gets or sets the the Harp synchronization input configuration.
        /// </summary>
        [TypeConverter(typeof(SingleDeviceFactoryConverter))]
        [Description("Specifies the configuration for the Harp synchronization input on the ONIX breakout board.")]
        [Category(DevicesCategory)]
        public ConfigureHarpSyncInput HarpInput
        {
            get => harpInput;
            set => SetDevice(ref harpInput, value);
        }

        /// <summary>
        /// Gets or sets the hardware memory monitor configuration.
        /// </summary>
        [TypeConverter(typeof(SingleDeviceFactoryConverter))]
        [Description("Specifies the configuration for the memory monitor device in the ONIX breakout board.")]
        [Category(DevicesCategory)]
        public ConfigureMemoryMonitor MemoryMonitor
        {
            get => memoryMonitor;
            set => SetDevice(ref memoryMonitor, value);
        }

        internal override void UpdateDeviceAddresses()
        {
            Heartbeat.DeviceAddress = 0;
            ClockOutput.DeviceAddress = 5;
            AnalogIO.DeviceAddress = 6;
            DigitalIO.DeviceAddress = 7;
            MemoryMonitor.DeviceAddress = 10;
            HarpInput.DeviceAddress = 12;
        }

        // NB: OnixContextTask is used even though inner devices are generic. This is Onix hardware and will never be anything else
        internal override IEnumerable<IDeviceConfiguration<OnixContextTask>> GetDevices()
        {
            yield return Heartbeat;
            yield return AnalogIO;
            yield return DigitalIO;
            yield return ClockOutput;
            yield return HarpInput;
            yield return MemoryMonitor;
        }
    }
}
