using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing.Design;
using System.Threading;

namespace OpenEphys.Onix1
{
    /// <summary>
    /// Configures an ONIX multifunction 64-channel headstage on the specified port.
    /// </summary>
    /// <remarks>
    /// Headstage-64 is a 1.5g serialized, multifunction headstage designed to function with passive
    /// probes such as tetrode microdrives, silicon arrays, EEG/ECOG arrays, etc. It provides the
    /// following features:
    /// <list type="bullet">
    /// <item><description>64 electrophysiology channels and 3 auxiliary channels sampled at 30 kHz per
    /// channel.</description></item>
    /// <item><description>A BNO055 9-axis IMU for real-time, 3D orientation tracking.</description></item>
    /// <item><description>Three TS4231 light to digital converters for real-time, 3D position tracking with
    /// HTC Vive base stations.</description></item>
    /// <item><description>A single electrical stimulator (current controlled, +/-15V compliance, automatic
    /// electrode discharge).</description></item>
    /// <item><description>Two optical stimulators (800 mA peak current per channel).</description></item>
    /// </list>
    /// </remarks>
    [Editor("OpenEphys.Onix1.Design.Headstage64Editor, OpenEphys.Onix1.Design", typeof(ComponentEditor))]
    [Description("Configures an ONIX multifunction 64-channel headstage.")]
    public class ConfigureHeadstage64 : MultiDeviceFactory<OnixContextTask>
    {
        PortName port;
        readonly ConfigureHeadstage64PortController PortControl = new();
        ConfigureRhd2164 rhd2164 = new();
        ConfigureBno055 bno055 = new();
        ConfigureTS4231V1 ts4231 = new();
        ConfigureHeadstage64ElectricalStimulator electricalStimulator = new();
        ConfigureHeadstage64OpticalStimulator opticalStimulator = new();

        /// <summary>
        /// Initializes a new instance of the <see cref="ConfigureHeadstage64"/> class.
        /// </summary>
        public ConfigureHeadstage64()
        {
            // WONTFIX: The issue with this headstage is that its locking voltage is far, far lower than the
            // voltage required for full functionality. Locking occurs at around 2V on the headstage (enough
            // to turn 1.8V on). Full functionality is at 5.0 volts. The FMC port voltage can only go down to
            // 3.3V, which means that its very hard to find the true lowest voltage for a lock and then add a
            // large offset to that. Fixing this requires a hardware change.
            Port = PortName.PortA;
            PortControl.HubConfiguration = HubConfiguration.Standard;
        }

        /// <summary>
        /// Gets or sets the Rhd2164 configuration.
        /// </summary>
        [Category(DevicesCategory)]
        [TypeConverter(typeof(SingleDeviceFactoryConverter))]
        [Description("Specifies the configuration for the Rhd2164 device in the headstage-64.")]
        public ConfigureRhd2164 Rhd2164
        {
            get => rhd2164;
            set => SetDevice(ref rhd2164, value);
        }

        /// <summary>
        /// Gets or sets the Bno055 9-axis inertial measurement unit configuration.
        /// </summary>
        [Category(DevicesCategory)]
        [TypeConverter(typeof(SingleDeviceFactoryConverter))]
        [Description("Specifies the configuration for the Bno055 device in the headstage-64.")]
        public ConfigureBno055 Bno055
        {
            get => bno055;
            set => SetDevice(ref bno055, value);
        }

        /// <summary>
        /// Gets or sets the SteamVR V1 basestation 3D tracking array configuration.
        /// </summary>
        [Category(DevicesCategory)]
        [TypeConverter(typeof(SingleDeviceFactoryConverter))]
        [Description("Specifies the configuration for the TS4231 device in the headstage-64.")]
        public ConfigureTS4231V1 TS4231
        {
            get => ts4231;
            set => SetDevice(ref ts4231, value);
        }

        /// <summary>
        /// Gets or sets onboard electrical stimulator configuration.
        /// </summary>
        /// <inheritdoc cref="ConfigureHeadstage64ElectricalStimulator"/>
        [Category(DevicesCategory)]
        [TypeConverter(typeof(SingleDeviceFactoryConverter))]
        [Description("Specifies the configuration for the ElectricalStimulator device in the headstage-64.")]
        [Editor("OpenEphys.Onix1.Design.Headstage64ElectricalStimulatorUITypeEditor, OpenEphys.Onix1.Design", typeof(UITypeEditor))]
        public ConfigureHeadstage64ElectricalStimulator ElectricalStimulator
        {
            get => electricalStimulator;
            set => SetDevice(ref electricalStimulator, value);
        }

        /// <summary>
        /// Gets or sets onboard optical stimulator configuration.
        /// </summary>
        /// <inheritdoc cref="ConfigureHeadstage64OpticalStimulator"/>
        [Category(DevicesCategory)]
        [TypeConverter(typeof(SingleDeviceFactoryConverter))]
        [Description("Specifies the configuration for the OpticalStimulator device in the headstage-64.")]
        [Editor("OpenEphys.Onix1.Design.Headstage64OpticalStimulatorUITypeEditor, OpenEphys.Onix1.Design", typeof(UITypeEditor))]
        public ConfigureHeadstage64OpticalStimulator OpticalStimulator
        {
            get => opticalStimulator;
            set => SetDevice(ref opticalStimulator, value);
        }

        /// <summary>
        /// Gets or sets the port.
        /// </summary>
        /// <remarks>
        /// The port is the physical connection to the ONIX breakout board and must be specified prior to
        /// operation.
        /// </remarks>
        [Description("Specifies the physical connection of the headstage to the ONIX breakout board.")]
        [Category(ConfigurationCategory)]
        public PortName Port
        {
            get { return port; }
            set
            {
                port = value;
                UpdateDeviceAddresses();
            }
        }

        internal override void UpdateDeviceAddresses()
        {
            var offset = (uint)port << 8;
            PortControl.DeviceAddress = (uint)port;
            Rhd2164.DeviceAddress = offset + 0;
            Bno055.DeviceAddress = offset + 1;
            TS4231.DeviceAddress = offset + 2;
            ElectricalStimulator.DeviceAddress = offset + 3;
            OpticalStimulator.DeviceAddress = offset + 4;
        }

        /// <summary>
        /// Gets or sets the port voltage override.
        /// </summary>
        /// <remarks>
        /// <para>
        /// If defined, it will override automated voltage discovery and apply the specified voltage to the
        /// headstage. If left blank, an automated headstage detection algorithm will attempt to communicate
        /// with the headstage and apply an appropriate voltage for stable operation. Because ONIX allows any
        /// coaxial tether to be used, some of which are thin enough to result in a significant voltage drop,
        /// its may be required to manually specify the port voltage.
        /// </para>
        /// <para>
        /// Warning: this device requires 5.0 V to 5.5 V, measured at the headstage, for proper operation.
        /// Supplying more than 5.5V at the headstage may damage it.
        /// </para>
        /// </remarks>
        [Description("If defined, it will override automated voltage discovery and apply the specified voltage " +
                     "to the headstage. Warning: this device requires 5.0V to 5.5V, measured at the headstage, " +
                     "for proper operation. Supplying higher voltages may result in damage to the headstage.")]
        [Category(ConfigurationCategory)]
        [TypeConverter(typeof(PortVoltageConverter))]
        public AutoPortVoltage PortVoltage
        {
            get => PortControl.PortVoltage;
            set => PortControl.PortVoltage = value;
        }

        internal override IEnumerable<IDeviceConfiguration<OnixContextTask>> GetDevices()
        {
            yield return PortControl;
            yield return Rhd2164;
            yield return Bno055;
            yield return TS4231;
            yield return ElectricalStimulator;
            yield return OpticalStimulator;
        }

        class ConfigureHeadstage64PortController : ConfigurePortController
        {
            public ConfigureHeadstage64PortController()
                : base(typeof(Headstage64PortController))
            {
            }

            protected override bool ConfigurePortVoltageOverride(DeviceContext device, double voltage)
            {
                // NB: Wait for 1 second to discharge the headstage in the case that they have e.g. just
                // restarted the workflow automatically with nearly no delay from the last run. 
                Thread.Sleep(1000);
                device.WriteRegister(PortController.PORTVOLTAGE, ToPortVoltageRegister(voltage));
                Thread.Sleep(500);
                return CheckLinkState(device);
            }

            protected override bool ConfigurePortVoltage(DeviceContext device, out double voltage)
            {
                // WONTFIX: It takes a huge amount of time to get to 0, almost 10 seconds. The best we can do
                // at the moment is drive port voltage to minimum which is an active process and then settle
                // from there to zero volts. This requires a hardware revision that discharges the headstage
                // between cycles to fix.
                const double ChargeVoltage = 10.0;
                const double MinVoltage = 3.3;
                const double MaxVoltage = 6.5;
                const double VoltageIncrement = 0.2;

                // NB: Wait for 1 second to discharge the headstage in the case that they have e.g. just
                // restarted the workflow automatically with nearly no delay from the last run.
                device.WriteRegister(PortController.PORTVOLTAGE, 0);
                Thread.Sleep(1000);

                // Start with brief high voltage to charge caps
                device.WriteRegister(PortController.PORTVOLTAGE, ToPortVoltageRegister(ChargeVoltage));
                Thread.Sleep(10);

                // Ramp voltage down to find the highest voltage at which the link is lost. If the link
                // holds down to MinVoltage, use one step below MinVoltage.
                voltage = MaxVoltage;
                var lockLost = false;
                foreach (var searchVoltage in SearchVoltages(MaxVoltage, MinVoltage, -VoltageIncrement))
                {
                    voltage = searchVoltage;
                    device.WriteRegister(PortController.PORTVOLTAGE, ToPortVoltageRegister(voltage));
                    Thread.Sleep(200);
                    if (!CheckLinkState(device))
                    {
                        if (voltage == MaxVoltage)
                        {
                            return false;
                        }

                        lockLost = true;
                        break;
                    }
                }

                if (!lockLost)
                {
                    voltage = Math.Round(MinVoltage - VoltageIncrement, 1);
                }

                device.WriteRegister(PortController.PORTVOLTAGE, ToPortVoltageRegister(MinVoltage));
                Thread.Sleep(100);
                device.WriteRegister(PortController.PORTVOLTAGE, 0);
                Thread.Sleep(1000);
                // NB: Empirical from tethers of different lengths. Targets 5.0 V to 5.3 V at the headstage,
                // which gives full operation while staying below the 5.5 V absolute maximum rating of its
                // components.
                voltage += 0.4 * voltage + 2.0;
                device.WriteRegister(PortController.PORTVOLTAGE, ToPortVoltageRegister(voltage));
                Thread.Sleep(200);
                return CheckLinkState(device);
            }
        }

        [EquivalentDataSource(typeof(PortController))]
        internal static class Headstage64PortController
        {
            public const int ID = PortController.ID;
            public const uint MinimumVersion = PortController.MinimumVersion;

            internal class NameConverter : DeviceNameConverter
            {
                public NameConverter()
                    : base(typeof(Headstage64PortController))
                {
                }
            }
        }
    }
}
