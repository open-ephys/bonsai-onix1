using System;
using System.Threading;

namespace OpenEphys.Onix1
{
    class ConfigureHeadstageNeuropixelsV2ePortController : ConfigurePortController
    {

        public ConfigureHeadstageNeuropixelsV2ePortController()
            : base(typeof(PortController))
        {
        }
        protected override bool ConfigurePortVoltage(DeviceContext device, out double voltage)
        {
            const double MinVoltage = 3.3;
            const double MaxVoltage = 5.5;
            const double VoltageOffset = 1.0;
            const double VoltageIncrement = 0.2;

            voltage = MinVoltage;
            foreach (var searchVoltage in SearchVoltages(MinVoltage, MaxVoltage, VoltageIncrement))
            {
                voltage = searchVoltage;
                SetVoltage(device, voltage);

                if (CheckLinkState(device))
                {
                    voltage = Math.Round(voltage + VoltageOffset, 1);
                    SetVoltage(device, voltage);
                    return CheckLinkState(device);
                }
            }

            return false;
        }

        void SetVoltage(DeviceContext device, double voltage)
        {
            device.WriteRegister(PortController.PORTVOLTAGE, 0);
            Thread.Sleep(200);
            device.WriteRegister(PortController.PORTVOLTAGE, ToPortVoltageRegister(voltage));
            Thread.Sleep(200);
        }
    }
}
