using ChargeDebug.Form;
using ChargeDebug.Service;
using DataModel;
using DevExpress.XtraRichEdit.Layout.Engine;
using DocumentFormat.OpenXml.Office.PowerPoint.Y2022.M03.Main;
using DocumentFormat.OpenXml.Wordprocessing;
using Log;
using System.Globalization;
using static ChargeDebug.Form.ACStartConfiguration;

#pragma warning disable
namespace ChargeDebug
{
    /// <summary>
    /// 设备启动管理器 - 管理多个设备的启动过程
    /// </summary>
    public class StartupManager
    {
        private readonly EquipmentModel _equipment;
        private readonly string _title;
        private uint _dcRunStatus;

        public void DCRunStatus(uint dcRunStatus)
        {
            _dcRunStatus = dcRunStatus;
        }

        public StartupManager(EquipmentModel equipment, string title)
        {
            _equipment = equipment;
            _title = title;
        }

        /// <summary>
        /// 处理设备故障
        /// </summary>
        public uint CheckDeviceStatus(uint acRunStatus, uint dcRunStatus)
        {
            // 检查设备运行状态 0x00-待机 0x01-启动过程中 0x02-运行 0x03-停机过程中 0xFF-故障
            if (dcRunStatus == 0x02)
            {
                return 0x02;
            }
            else if ((acRunStatus == 0x00) && (dcRunStatus == 0x00))
            {
                return 0x00;
            }
            else
            {
                if ((acRunStatus == 0xFF) || (dcRunStatus == 0xFF))
                {
                    return 0xFF;
                }
                else if ((acRunStatus == 0x01) || (dcRunStatus == 0x01))
                {
                    return 0x01;
                }
                else
                {
                    return 0x03;
                }
            }
        }

        /// <summary>
        /// 启动设备
        /// </summary>
        public async Task<bool> StartDeviceAsync(ConfigurationData configData, bool flagbit)
        {
            try
            {
                // 步骤1: 发送保护参数52YCC
                bool protectparameters = await SendProtectionParams52YCC(configData);
                if (!protectparameters)
                {
                    return false;
                }

                // 步骤2: 发送保护参数62YCC
                bool protectparameters1 = await SendProtectionParams62YCC(configData);
                if (!protectparameters1)
                {
                    return false;
                }

                // 步骤3: 发送控制参数32YCC
                bool controlparameters = await SendControlParams32YCC(configData);
                if (!controlparameters)
                {
                    return false;
                }

                // 步骤3: 发送工步参数22YCC
                bool processparameters = await SendStepParams22YCC(configData);
                if (!processparameters)
                {
                    return false;
                }

                if (!flagbit)
                {
                    return true;
                }

                //等待设备启动成功
                LogService.Log("等待设备启动:30S");
                var stopwatch = System.Diagnostics.Stopwatch.StartNew();

                while (stopwatch.ElapsedMilliseconds < 30000)
                {
                    if (_dcRunStatus == 0x02)
                    {
                        LogService.Log("状态变为0x02，设备启动完成。");
                        return true;
                    }
                    await Task.Delay(200); // 每100ms检查一次，可根据需要调整间隔
                }

                LogService.Log($"等待超时，当前状态:{_dcRunStatus}");
                return false;
            }
            catch (Exception ex)
            {
                throw new Exception($"设备启动失败: {ex.Message}");
            }
        }

        public async Task<bool> DeviceSetParameters(ConfigurationData configData, bool flagbit)
        {
            try
            {
                if (flagbit)
                {
                    // 步骤1: 发送保护参数52YCC
                    bool protectparameters = await SendProtectionParams52YCC(configData);
                    if (!protectparameters)
                    {
                        return false;
                    }

                    // 步骤2: 发送保护参数62YCC
                    bool protectparameters1 = await SendProtectionParams62YCC(configData);
                    if (!protectparameters1)
                    {
                        return false;
                    }
                }

                // 步骤3: 发送控制参数32YCC
                bool controlparameters = await SendControlParams32YCC(configData);
                if (!controlparameters)
                {
                    return false;
                }

                // 步骤3: 发送工步参数22YCC
                bool processparameters = await SendStepParams22YCC(configData);
                if (!processparameters)
                {
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                throw new Exception($"设备启动失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 启动AC通道
        /// </summary>
        public async Task<bool> ACStartDeviceAsync(ACConfigurationData configData)
        {
            try
            {
                // 步骤1: 发送AC侧控制指令1AXCC
                bool protectparameters = await SendProtectionParams1AXCC(configData);
                if (!protectparameters)
                {
                    return false;
                }

                // 步骤2: 发送保护参数2AXCC
                if (configData.StartMode == "指令控制启动")
                {
                    bool protectparameters1 = await SendProtectionParams2AXCC(configData);
                    if (!protectparameters1)
                    {
                        return false;
                    }
                }

                return true;
            }
            catch (Exception ex)
            {
                throw new Exception($"设备控制失败: {ex.Message}");
            }
        }

        private async Task<bool> SendProtectionParams2AXCC(ACConfigurationData configData)
        {
            try
            {
                // 通道号 (从标题中提取，如"通道1" -> 1)
                uint channelNum = Convert.ToUInt32(_title.Substring(_title.Length - 1, 1));
                //发送CANID
                uint sendCanId = 0x2A0CC + (channelNum - 1) * 0x100;
                //接收CANID
                uint receiveCanId = 0x2CCA0 + (channelNum - 1) * 0x01;

                // 构造保护参数数据
                byte[] data = new byte[8];

                switch (configData.RunMode)
                {
                    case "恒定并网直流恒压运行":
                        data[0] = 0x01;
                        data[3] = 0x00;
                        data[4] = 0x00;
                        data[5] = 0x00;
                        data[6] = 0x00;
                        data[7] = 0x00;
                        if (configData.DynamicParameters.TryGetValue("ConstantVoltage", out string? voltageValueStr) &&
                                double.TryParse(voltageValueStr, out double voltageValue))
                        {
                            // 控制参数1
                            int controlparameters1 = (int)(voltageValue * 10);
                            data[1] = (byte)(controlparameters1 & 0xFF);           // 最低有效字节
                            data[2] = (byte)((controlparameters1 >> 8) & 0xFF);    // 次低有效字节
                        }
                        break;

                    case "交流恒功率运行":
                        data[0] = 0x02;
                        data[1] = 0x00;
                        data[2] = 0x00;
                        data[7] = 0x00;
                        if (configData.DynamicParameters.TryGetValue("ConstantActivePower", out string? activepowerValueStr) &&
                                double.TryParse(activepowerValueStr, out double activepowerValue))
                        {
                            // 控制参数1
                            int controlparameters1 = (int)(activepowerValue * 10);
                            
                            data[3] = (byte)(controlparameters1 & 0xFF);           // 最低有效字节
                            data[4] = (byte)((controlparameters1 >> 8) & 0xFF);    // 次低有效字节

                            if (configData.DynamicParameters.TryGetValue("ConstantReactivePower", out string? reactivepowerValueStr) &&
                                double.TryParse(reactivepowerValueStr, out double reactivepowerValue))
                            {
                                // 控制参数2
                                int controlparameters2 = (int)(reactivepowerValue * 10);
                                data[5] = (byte)(controlparameters2 & 0xFF);
                                data[6] = (byte)((controlparameters2 >> 8) & 0xFF);
                            }
                        }
                        break;

                    case "电池电压恒定母线运行":
                        data[0] = 0x11;
                        data[3] = 0x00;
                        data[4] = 0x00;
                        data[5] = 0x00;
                        data[6] = 0x00;
                        data[7] = 0x00;
                        if (configData.DynamicParameters.TryGetValue("ConstantBatteryVoltage", out string? batteryVoltageValueStr) &&
                                double.TryParse(batteryVoltageValueStr, out double batteryVoltageValue))
                        {
                            // 控制参数1
                            int controlparameters1 = (int)(batteryVoltageValue * 10);

                            data[1] = (byte)(controlparameters1 & 0xFF);           // 最低有效字节
                            data[2] = (byte)((controlparameters1 >> 8) & 0xFF);    // 次低有效字节
                        }
                        break;

                    case "恒母线电流运行":
                        data[0] = 0x03;
                        data[3] = 0x00;
                        data[4] = 0x00;
                        data[5] = 0x00;
                        data[6] = 0x00;
                        data[7] = 0x00;
                        if (configData.DynamicParameters.TryGetValue("ConstantBusCurrent", out string? busCurrentValueStr) &&
                                double.TryParse(busCurrentValueStr, out double busCurrentValue))
                        {
                            // 控制参数1：母线电流，单位A，放大10倍存入data[1..2]
                            int controlparameters1 = (int)(busCurrentValue * 10);
                            data[1] = (byte)(controlparameters1 & 0xFF);           // 最低有效字节
                            data[2] = (byte)((controlparameters1 >> 8) & 0xFF);    // 次低有效字节
                        }
                        break;

                    case "离网运行":
                        data[0] = 0x04;
                        data[5] = 0x00;
                        data[6] = 0x00;
                        data[7] = 0x00;
                        // 控制参数1：离网电压，单位V，放大10倍存入data[1..2]
                        if (configData.DynamicParameters.TryGetValue("OffGridVoltage", out string? offGridVoltageStr) &&
                                double.TryParse(offGridVoltageStr, out double offGridVoltage))
                        {
                            int controlparameters1 = (int)(offGridVoltage * 10);
                            data[1] = (byte)(controlparameters1 & 0xFF);           // 最低有效字节
                            data[2] = (byte)((controlparameters1 >> 8) & 0xFF);    // 次低有效字节

                            // 控制参数2：离网频率，单位Hz，放大10倍存入data[3..4]
                            if (configData.DynamicParameters.TryGetValue("OffGridFrequency", out string? offGridFreqStr) &&
                                    double.TryParse(offGridFreqStr, out double offGridFreq))
                            {
                                int controlparameters2 = (int)(offGridFreq * 10);
                                data[3] = (byte)(controlparameters2 & 0xFF);
                                data[4] = (byte)((controlparameters2 >> 8) & 0xFF);
                            }
                        }
                        break;

                    default:
                        data[0] = 0x00;
                        data[1] = 0x00;
                        data[2] = 0x00;
                        data[3] = 0x00;
                        data[4] = 0x00;
                        data[5] = 0x00;
                        data[6] = 0x00;
                        data[7] = 0x00;
                        break;
                }

                // 构造通道键
                string channelKey = CANManager.GetChannelKey(_equipment.DeviceIndex, _equipment.CanIndex);

                int number = 0;
                while (number < 3)
                {
                    CANManager.Instance.SendCommand
                    (
                        _equipment.DeviceIndex,
                        _equipment.CanIndex,
                        sendCanId,
                        data
                    );

                    var response = await CANManager.Instance.ReceiveFrameAsync(channelKey, receiveCanId, 50);

                    if (response.data != null)
                    {
                        // 验证数据是否写入
                        if (!data.SequenceEqual(response.data))
                        {
                            number++;
                        }
                        else
                        {
                            break;
                        }
                    }
                    else
                    {
                        number++;
                    }
                }

                return true;
            }
            catch (Exception ex)
            {
                throw new Exception($"发送AC侧控制指令失败: {ex.Message}");
            }
        }

        private async Task<bool> SendProtectionParams1AXCC(ACConfigurationData configData)
        {
            try
            {
                // 通道号 (从标题中提取，如"通道1" -> 1)
                uint channelNum = Convert.ToUInt32(_title.Substring(_title.Length - 1, 1));
                //发送CANID
                uint sendCanId = 0x1A0CC + (channelNum - 1) * 0x100;
                //接收CANID
                uint receiveCanId = 0x1CCA0 + (channelNum - 1) * 0x01;

                // 构造保护参数数据
                byte[] data = new byte[8];
                data[0] = 0x00;
                data[1] = 0x00;
                data[2] = 0x00;
                data[3] = 0x00;
                data[5] = 0x00;
                data[6] = 0x00;
                data[7] = 0x00;

                switch (configData.StartMode)
                {
                    case "自启动":
                        data[4] = 0x00;
                        break;

                    case "指令控制启动":
                        data[4] = 0x01;
                        break;

                    default:
                        data[4] = 0x00;
                        break;
                }
                // 构造通道键
                string channelKey = CANManager.GetChannelKey(_equipment.DeviceIndex, _equipment.CanIndex);

                int number = 0;
                while (number < 3)
                {
                    CANManager.Instance.SendCommand
                    (
                        _equipment.DeviceIndex,
                        _equipment.CanIndex,
                        sendCanId,
                        data
                    );

                    var response = await CANManager.Instance.ReceiveFrameAsync(channelKey, receiveCanId, 50);

                    if (response.data != null)
                    {
                        // 验证数据是否写入
                        if (!data.SequenceEqual(response.data))
                        {
                            number++;
                        }
                        else
                        {
                            break;
                        }
                    }
                    else
                    {
                        number++;
                    }
                }

                return true;
            }
            catch (Exception ex)
            {
                throw new Exception($"发送AC侧控制指令失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 启动设备-静置
        /// </summary>  
        public async Task<bool> StartCurrent(ConfigurationData configData)
        {
            try
            {
                // 步骤1: 发送保护参数52YCC
                bool protectparameters = await SendProtectionParams52YCC(configData);
                if (!protectparameters)
                {
                    return false;
                }

                // 步骤2: 发送保护参数62YCC
                bool protectparameters1 = await SendProtectionParams62YCC(configData);
                if (!protectparameters1)
                {
                    return false;
                }

                configData.WorkingMode = "静置";

                // 步骤3: 发送控制参数32YCC
                //bool controlparameters = await SendControlParams32YCC(configData);
                //if (!controlparameters)
                //{
                //    return false;
                //}

                // 步骤4: 发送工步参数22YCC
                bool processparameters = await SendStepParams22YCC(configData);
                if (!processparameters)
                {
                    return false;
                }

                //return true;
                LogService.Log("等待设备启动:30S");
                var stopwatch = System.Diagnostics.Stopwatch.StartNew();

                while (stopwatch.ElapsedMilliseconds < 30000)
                {
                    if (_dcRunStatus == 0x02)
                    {
                        LogService.Log("状态变为0x02，设备启动完成。");
                        return true;
                    }
                    await Task.Delay(200); // 每100ms检查一次，可根据需要调整间隔
                }

                LogService.Log($"等待超时，当前状态:{_dcRunStatus}");
                return false;
            }
            catch (Exception ex)
            {
                throw new Exception($"设备启动失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 设置参数
        /// </summary>
        public async Task<bool> SetParameters(uint workstepcode, double currentValue, double voltageValue)
        {
            try
            {
                if (_dcRunStatus == 0x02)
                //if (true)
                {
                    //步骤1: 发送控制参数32YCC
                    bool controlparameters = await SendControlParams32YCC(currentValue, voltageValue);
                    if (!controlparameters)
                    {
                        return false;
                    }

                    // 步骤2: 发送工步参数22YCC
                    bool processparameters = await SendStepParams22YCC(workstepcode);
                    if (!processparameters)
                    {
                        return false;
                    }

                    return true;
                }
                else
                {
                    return false;
                }
            }
            catch (Exception ex)
            {
                throw new Exception($"设备设置参数: {ex.Message}");
            }
        }

        /// <summary>
        /// 设置参数
        /// </summary>
        public async Task<bool> ACSetParameters(uint workstepcode, double currentValue, double voltageValue)
        {
            try
            {
                if (_dcRunStatus == 0x02)
                //if (true)
                {
                    //步骤1: 发送控制参数32YCC
                    bool controlparameters = await SendControlParams32YCC(currentValue, voltageValue);
                    if (!controlparameters)
                    {
                        return false;
                    }

                    // 步骤2: 发送工步参数22YCC
                    bool processparameters = await SendStepParams22YCC(workstepcode);
                    if (!processparameters)
                    {
                        return false;
                    }

                    return true;
                }
                else
                {
                    return false;
                }
            }
            catch (Exception ex)
            {
                throw new Exception($"设备设置参数: {ex.Message}");
            }
        }

        /// <summary>
        /// 发送保护参数52YCC
        /// </summary>
        private async Task<bool> SendProtectionParams52YCC(ConfigurationData configData)
        {
            try
            {
                // 通道号 (从标题中提取，如"通道1" -> 1)
                uint channelNum = Convert.ToUInt32(_title.Substring(_title.Length - 1, 1));
                //发送CANID
                uint sendCanId = 0x520CC + (channelNum - 1) * 0x100;
                //接收CANID
                uint receiveCanId = 0x5CC20 + (channelNum - 1) * 0x01;

                // 构造保护参数数据
                byte[] data = new byte[8];

                short overVoltageValue = (short)(double.Parse(configData.OverVoltage, CultureInfo.InvariantCulture) * 10);
                data[0] = (byte)(overVoltageValue & 0xFF);        // 低字节
                data[1] = (byte)((overVoltageValue >> 8) & 0xFF); // 高字节

                short underVoltageValue = (short)(double.Parse(configData.UnderVoltage, CultureInfo.InvariantCulture) * 10);
                data[2] = (byte)(underVoltageValue & 0xFF);       // 低字节
                data[3] = (byte)((underVoltageValue >> 8) & 0xFF);// 高字节

                short overCurrentValue = (short)(double.Parse(configData.OverCurrent, CultureInfo.InvariantCulture) * 10);
                data[4] = (byte)(overCurrentValue & 0xFF);        // 低字节
                data[5] = (byte)((overCurrentValue >> 8) & 0xFF); // 高字节

                short underCurrentValue = (short)(double.Parse(configData.UnderCurrent, CultureInfo.InvariantCulture) * 10);
                data[6] = (byte)(underCurrentValue & 0xFF);       // 低字节
                data[7] = (byte)((underCurrentValue >> 8) & 0xFF);// 高字节

                // 构造通道键
                string channelKey = CANManager.GetChannelKey(_equipment.DeviceIndex, _equipment.CanIndex);

                int number = 0;
                while (number < 5)
                {
                    CANManager.Instance.SendCommand
                    (
                        _equipment.DeviceIndex,
                        _equipment.CanIndex,
                        sendCanId,
                        data
                    );

                    var response = await CANManager.Instance.ReceiveFrameAsync(channelKey, receiveCanId, 50);

                    if (response.data != null)
                    {
                        // 验证数据是否写入
                        if (!data.SequenceEqual(response.data))
                        {
                            number++;
                        }
                        else
                        {
                            break;
                        }
                    }
                    else
                    {
                        number++;
                    }
                    await Task.Delay(50);
                }

                return true;
            }
            catch (Exception ex)
            {
                throw new Exception($"发送保护参数52YCC失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 发送保护参数62YCC
        /// </summary>
        private async Task<bool> SendProtectionParams62YCC(ConfigurationData configData)
        {
            try
            {
                // 通道号 (从标题中提取，如"通道1" -> 1)
                uint channelNum = Convert.ToUInt32(_title.Substring(_title.Length - 1, 1));
                //发送CANID
                uint sendCanId = 0x620CC + (channelNum - 1) * 0x100;
                //接收CANID
                uint receiveCanId = 0x6CC20 + (channelNum - 1) * 0x01;

                // 构造保护参数数据
                byte[] data = new byte[8];

                short overPowerValue = (short)(double.Parse(configData.OverPower, CultureInfo.InvariantCulture) * 10);
                data[0] = (byte)(overPowerValue & 0xFF);        // 低字节
                data[1] = (byte)((overPowerValue >> 8) & 0xFF); // 高字节

                short underPowerValue = (short)(double.Parse(configData.UnderPower, CultureInfo.InvariantCulture) * 10);
                data[2] = (byte)(underPowerValue & 0xFF);       // 低字节
                data[3] = (byte)((underPowerValue >> 8) & 0xFF);// 高字节

                data[4] = 0x00;
                data[5] = 0x00;
                data[6] = 0x00;
                data[7] = 0x00;

                // 构造通道键
                string channelKey = CANManager.GetChannelKey(_equipment.DeviceIndex, _equipment.CanIndex);

                int number = 0;
                while (number < 5)
                {
                    CANManager.Instance.SendCommand
                    (
                        _equipment.DeviceIndex,
                        _equipment.CanIndex,
                        sendCanId,
                        data
                    );

                    var response = await CANManager.Instance.ReceiveFrameAsync(channelKey, receiveCanId, 50);

                    if (response.data != null)
                    {
                        // 验证数据是否写入
                        if (!data.SequenceEqual(response.data))
                        {
                            number++;
                        }
                        else
                        {
                            break;
                        }
                    }
                    else
                    {
                        number++;
                    }
                    await Task.Delay(50);
                }

                return true;
            }
            catch (Exception ex)
            {
                throw new Exception($"发送保护参数62YCC失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 发送控制参数32YCC
        /// </summary>
        private async Task<bool> SendControlParams32YCC(ConfigurationData configData)
        {
            try
            {
                // 通道号 (从标题中提取，如"通道1" -> 1)
                uint channelNum = Convert.ToUInt32(_title.Substring(_title.Length - 1, 1));
                //发送CANID
                uint sendCanId = 0x320CC + (channelNum - 1) * 0x100;
                //接收CANID
                uint receiveCanId = 0x3CC20 + (channelNum - 1) * 0x01;

                // 构造保护参数数据
                byte[] data = new byte[8];

                switch (configData.WorkingMode)
                {
                    case "恒流充电":
                        if (configData.DynamicParameters.TryGetValue("ConstantCurrentCharge_Current", out string? currentValueStr) &&
                            double.TryParse(currentValueStr, out double currentValue))
                        {
                            // 控制参数1
                            int controlparameters1 = (int)(currentValue * 100);
                            data[0] = (byte)(controlparameters1 & 0xFF);           // 最低有效字节
                            data[1] = (byte)((controlparameters1 >> 8) & 0xFF);    // 次低有效字节
                            data[2] = (byte)((controlparameters1 >> 16) & 0xFF);   // 次高有效字节
                            data[3] = (byte)((controlparameters1 >> 24) & 0xFF);   // 最高有效字节

                            if (configData.DynamicParameters.TryGetValue("ConstantCurrentCharge_VoltageLimit", out string? voltageValueStr) &&
                                double.TryParse(voltageValueStr, out double voltageValue))
                            {
                                // 控制参数2
                                int controlparameters2 = (int)(voltageValue * 100);
                                data[4] = (byte)(controlparameters2 & 0xFF);
                                data[5] = (byte)((controlparameters2 >> 8) & 0xFF);
                                data[6] = (byte)((controlparameters2 >> 16) & 0xFF);
                                data[7] = (byte)((controlparameters2 >> 24) & 0xFF);
                            }
                        }
                        break;

                    case "恒流放电":
                        if (configData.DynamicParameters.TryGetValue("ConstantCurrentDischarge_Current", out string? discurrentValueStr) &&
                            double.TryParse(discurrentValueStr, out double discurrentValue))
                        {
                            // 控制参数1
                            int controlparameters1 = (int)(discurrentValue * 100);
                            data[0] = (byte)(controlparameters1 & 0xFF);           // 最低有效字节
                            data[1] = (byte)((controlparameters1 >> 8) & 0xFF);    // 次低有效字节
                            data[2] = (byte)((controlparameters1 >> 16) & 0xFF);   // 次高有效字节
                            data[3] = (byte)((controlparameters1 >> 24) & 0xFF);   // 最高有效字节

                            if (configData.DynamicParameters.TryGetValue("ConstantCurrentCharge_VoltageLimit", out string? disvoltageValueStr) &&
                                double.TryParse(disvoltageValueStr, out double disvoltageValue))
                            {
                                // 控制参数2
                                int controlparameters2 = (int)(disvoltageValue * 100);
                                data[4] = (byte)(controlparameters2 & 0xFF);
                                data[5] = (byte)((controlparameters2 >> 8) & 0xFF);
                                data[6] = (byte)((controlparameters2 >> 16) & 0xFF);
                                data[7] = (byte)((controlparameters2 >> 24) & 0xFF);
                            }
                        }
                        break;

                    case "恒压充电":
                        if (configData.DynamicParameters.TryGetValue("ConstantVoltageCharge_CurrentLimit", out string? limitchargingcurrent) &&
                            double.TryParse(limitchargingcurrent, out double setlimitchargingcurrent))
                        {
                            // 控制参数1
                            int controlparameters1 = (int)(setlimitchargingcurrent * 100);
                            data[0] = (byte)(controlparameters1 & 0xFF);           // 最低有效字节
                            data[1] = (byte)((controlparameters1 >> 8) & 0xFF);    // 次低有效字节
                            data[2] = (byte)((controlparameters1 >> 16) & 0xFF);   // 次高有效字节
                            data[3] = (byte)((controlparameters1 >> 24) & 0xFF);   // 最高有效字节

                            if (configData.DynamicParameters.TryGetValue("ConstantVoltageCharge_Voltage", out string? voltage) &&
                                double.TryParse(voltage, out double setvoltage))
                            {
                                // 控制参数2
                                uint controlparameters2 = (uint)(setvoltage * 100);
                                data[4] = (byte)(controlparameters2 & 0xFF);
                                data[5] = (byte)((controlparameters2 >> 8) & 0xFF);
                                data[6] = (byte)((controlparameters2 >> 16) & 0xFF);
                                data[7] = (byte)((controlparameters2 >> 24) & 0xFF);
                            }
                        }
                        break;

                    case "恒压放电":
                        if (configData.DynamicParameters.TryGetValue("ConstantVoltageDischarge_CurrentLimit", out string? limitdischargingcurrent) &&
                            double.TryParse(limitdischargingcurrent, out double setlimitdischargingcurrent))
                        {
                            // 控制参数1
                            int controlparameters1 = (int)(setlimitdischargingcurrent * 100);
                            data[0] = (byte)(controlparameters1 & 0xFF);           // 最低有效字节
                            data[1] = (byte)((controlparameters1 >> 8) & 0xFF);    // 次低有效字节
                            data[2] = (byte)((controlparameters1 >> 16) & 0xFF);   // 次高有效字节
                            data[3] = (byte)((controlparameters1 >> 24) & 0xFF);   // 最高有效字节

                            if (configData.DynamicParameters.TryGetValue("ConstantVoltageDischarge_Voltage", out string? voltage) &&
                                double.TryParse(voltage, out double setvoltage))
                            {
                                // 控制参数2
                                int controlparameters2 = (int)(setvoltage * 100);
                                data[4] = (byte)(controlparameters2 & 0xFF);
                                data[5] = (byte)((controlparameters2 >> 8) & 0xFF);
                                data[6] = (byte)((controlparameters2 >> 16) & 0xFF);
                                data[7] = (byte)((controlparameters2 >> 24) & 0xFF);
                            }
                        }
                        break;

                    case "恒功率充电":
                        if (configData.DynamicParameters.TryGetValue("ConstantPowerCharge_Power", out string? power) &&
                            double.TryParse(power, out double setpower))
                        {
                            // 控制参数1
                            int controlparameters1 = (int)(setpower * 100);
                            data[0] = (byte)(controlparameters1 & 0xFF);           // 最低有效字节
                            data[1] = (byte)((controlparameters1 >> 8) & 0xFF);    // 次低有效字节
                            data[2] = (byte)((controlparameters1 >> 16) & 0xFF);   // 次高有效字节
                            data[3] = (byte)((controlparameters1 >> 24) & 0xFF);   // 最高有效字节

                            if (configData.DynamicParameters.TryGetValue("ConstantPowerCharge_CurrentLimit", out string? limitcurrent) &&
                                double.TryParse(limitcurrent, out double setlimitcurrent))
                            {
                                // 控制参数2
                                int controlparameters2 = (int)(setlimitcurrent * 100);
                                data[4] = (byte)(controlparameters2 & 0xFF);
                                data[5] = (byte)((controlparameters2 >> 8) & 0xFF);
                                data[6] = (byte)((controlparameters2 >> 16) & 0xFF);
                                data[7] = (byte)((controlparameters2 >> 24) & 0xFF);
                            }
                        }
                        break;

                    case "恒功率放电":
                        if (configData.DynamicParameters.TryGetValue("ConstantPowerDischarge_Power", out string? dispower) &&
                            double.TryParse(dispower, out double setdispower))
                        {
                            // 控制参数1
                            int controlparameters1 = (int)(setdispower * 100);
                            data[0] = (byte)(controlparameters1 & 0xFF);           // 最低有效字节
                            data[1] = (byte)((controlparameters1 >> 8) & 0xFF);    // 次低有效字节
                            data[2] = (byte)((controlparameters1 >> 16) & 0xFF);   // 次高有效字节
                            data[3] = (byte)((controlparameters1 >> 24) & 0xFF);   // 最高有效字节

                            if (configData.DynamicParameters.TryGetValue("ConstantPowerDischarge_CurrentLimit", out string? limitdiscurrent) &&
                                double.TryParse(limitdiscurrent, out double setlimitdiscurrent))
                            {
                                // 控制参数2
                                int controlparameters2 = (int)(setlimitdiscurrent * 100);
                                data[4] = (byte)(controlparameters2 & 0xFF);
                                data[5] = (byte)((controlparameters2 >> 8) & 0xFF);
                                data[6] = (byte)((controlparameters2 >> 16) & 0xFF);
                                data[7] = (byte)((controlparameters2 >> 24) & 0xFF);
                            }
                        }
                        break;

                    default:
                        return true;
                }

                // 构造通道键
                string channelKey = CANManager.GetChannelKey(_equipment.DeviceIndex, _equipment.CanIndex);

                int number = 0;
                while (number < 5)
                {
                    CANManager.Instance.SendCommand
                    (
                        _equipment.DeviceIndex,
                        _equipment.CanIndex,
                        sendCanId,
                        data
                    );

                    var response = await CANManager.Instance.ReceiveFrameAsync(channelKey, receiveCanId, 50);

                    if (response.data != null)
                    {
                        // 验证数据是否写入
                        if (!data.SequenceEqual(response.data))
                        {
                            number++;
                        }
                        else
                        {
                            break;
                        }
                    }
                    else
                    {
                        number++;
                    }
                    await Task.Delay(50);
                }

                return true;
            }
            catch (Exception ex)
            {
                throw new Exception($"发送控制参数32YCC失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 发送控制参数32YCC
        /// </summary>
        private async Task<bool> SendControlParams32YCC(double currentValue, double voltageValue)
        {
            try
            {
                // 通道号 (从标题中提取，如"通道1" -> 1)
                uint channelNum = Convert.ToUInt32(_title.Substring(_title.Length - 1, 1));
                //发送CANID
                uint sendCanId = 0x320CC + (channelNum - 1) * 0x100;
                //接收CANID
                uint receiveCanId = 0x3CC20 + (channelNum - 1) * 0x01;

                // 构造保护参数数据
                byte[] data = new byte[8];

                // 控制参数1
                int controlparameters1 = (int)(currentValue * 100);
                data[0] = (byte)(controlparameters1 & 0xFF);           // 最低有效字节
                data[1] = (byte)((controlparameters1 >> 8) & 0xFF);    // 次低有效字节
                data[2] = (byte)((controlparameters1 >> 16) & 0xFF);   // 次高有效字节
                data[3] = (byte)((controlparameters1 >> 24) & 0xFF);   // 最高有效字节

                // 控制参数2
                int controlparameters2 = (int)(voltageValue * 100);
                data[4] = (byte)(controlparameters2 & 0xFF);
                data[5] = (byte)((controlparameters2 >> 8) & 0xFF);
                data[6] = (byte)((controlparameters2 >> 16) & 0xFF);
                data[7] = (byte)((controlparameters2 >> 24) & 0xFF);

                // 构造通道键
                string channelKey = CANManager.GetChannelKey(_equipment.DeviceIndex, _equipment.CanIndex);

                int number = 0;
                while (number < 5)
                {
                    CANManager.Instance.SendCommand
                    (
                        _equipment.DeviceIndex,
                        _equipment.CanIndex,
                        sendCanId,
                        data
                    );

                    var response = await CANManager.Instance.ReceiveFrameAsync(channelKey, receiveCanId, 50);

                    if (response.data != null)
                    {
                        // 验证数据是否写入
                        if (!data.SequenceEqual(response.data))
                        {
                            number++;
                        }
                        else
                        {
                            break;
                        }
                    }
                    else
                    {
                        number++;
                    }

                    await Task.Delay(50);
                }

                return true;
            }
            catch (Exception ex)
            {
                throw new Exception($"发送控制参数32YCC失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 发送工步参数22YCC
        /// </summary>
        private async Task<bool> SendStepParams22YCC(ConfigurationData configData)
        {
            try
            {
                // 通道号 (从标题中提取，如"通道1" -> 1)
                uint channelNum = Convert.ToUInt32(_title.Substring(_title.Length - 1, 1));
                //发送CANID
                uint sendCanId = 0x220CC + (channelNum - 1) * 0x100;
                //接收CANID
                uint receiveCanId = 0x2CC20 + (channelNum - 1) * 0x01;

                // 构造数据
                byte[] data = new byte[8];

                switch (configData.WorkingMode)
                {
                    case "恒流充电":
                        data[0] = 0x03;
                        break;
                    case "恒流放电":
                        data[0] = 0x23;
                        break;
                    case "恒压充电":
                        data[0] = 0x02;
                        break;
                    case "恒压放电":
                        data[0] = 0x22;
                        break;
                    case "恒功率充电":
                        data[0] = 0x01;
                        break;
                    case "恒功率放电":
                        data[0] = 0x21;
                        break;
                    case "搁置":
                        data[0] = 0x05;
                        break;
                    case "静置":
                        data[0] = 0x06;
                        break;
                    case "停机":
                        data[0] = 0x00;
                        break;

                    default:
                        data[0] = 0x00;
                        break;
                }

                data[1] = 0x00;
                data[2] = 0x00;
                data[3] = 0x00;
                data[4] = 0x00;
                data[5] = 0x00;
                data[6] = 0x00;
                data[7] = 0x00;

                // 构造通道键
                string channelKey = CANManager.GetChannelKey(_equipment.DeviceIndex, _equipment.CanIndex);

                int number = 0;
                while (number < 5)
                {
                    CANManager.Instance.SendCommand
                    (
                        _equipment.DeviceIndex,
                        _equipment.CanIndex,
                        sendCanId,
                        data
                    );

                    var response = await CANManager.Instance.ReceiveFrameAsync(channelKey, receiveCanId, 50);

                    if (response.data != null)
                    {
                        // 验证数据是否写入
                        if (!data.SequenceEqual(response.data))
                        {
                            number++;
                        }
                        else
                        {
                            break;
                        }
                    }
                    else
                    {
                        number++;
                    }

                    await Task.Delay(50);
                }

                return true;
            }
            catch (Exception ex)
            {
                throw new Exception($"发送工步参数22YCC失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 发送工步参数22YCC
        /// </summary>
        private async Task<bool> SendStepParams22YCC(uint workstepcode)
        {
            try
            {
                // 通道号 (从标题中提取，如"通道1" -> 1)
                uint channelNum = Convert.ToUInt32(_title.Substring(_title.Length - 1, 1));
                //发送CANID
                uint sendCanId = 0x220CC + (channelNum - 1) * 0x100;
                //接收CANID
                uint receiveCanId = 0x2CC20 + (channelNum - 1) * 0x01;

                // 构造数据
                byte[] data = new byte[8];
                data[0] = (byte)workstepcode;
                data[1] = 0x00;
                data[2] = 0x00;
                data[3] = 0x00;
                data[4] = 0x00;
                data[5] = 0x00;
                data[6] = 0x00;
                data[7] = 0x00;

                // 构造通道键
                string channelKey = CANManager.GetChannelKey(_equipment.DeviceIndex, _equipment.CanIndex);

                int number = 0;
                while (number < 5)
                {
                    CANManager.Instance.SendCommand
                    (
                        _equipment.DeviceIndex,
                        _equipment.CanIndex,
                        sendCanId,
                        data
                    );

                    var response = await CANManager.Instance.ReceiveFrameAsync(channelKey, receiveCanId, 50);

                    if (response.data != null)
                    {
                        // 验证数据是否写入
                        if (!data.SequenceEqual(response.data))
                        {
                            number++;
                        }
                        else
                        {
                            break;
                        }
                    }
                    else
                    {
                        number++;
                    }

                    await Task.Delay(50);
                }

                return true;
            }
            catch (Exception ex)
            {
                throw new Exception($"发送工步参数22YCC失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 12YCC 下发步参数指令
        /// </summary>
        /// <param name="autoCalEnable">自动校准：true开启(Byte3=0x01)，false关闭(Byte3=0x00)</param>
        /// <returns>true: 下发且校验应答成功；false: 重试耗尽仍应答异常/无应答</returns>
        public async Task<bool> SendStepParams12YCC(bool autoCalEnable)
        {
            // 常量定义，方便后续协议修改
            const int MaxRetryCount = 5;
            const int FrameTimeoutMs = 50;
            const int RetryIntervalMs = 50;
            const uint SendCanIdBase = 0x120CC;
            const uint SendCanIdStep = 0x100;
            const uint ReceiveCanIdBase = 0x1CC20;
            const uint ReceiveCanIdStep = 0x01;

            try
            {
                // 解析通道号：适配【交流A柜-通道AC1/DC1】【交流A柜-通道DC2】格式
                if (!TryParseChannelNumber(_title, out uint channelNum))
                {
                    throw new InvalidOperationException($"无法从标题【{_title}】解析通道号，格式示例：交流A柜-通道AC1/DC1");
                }

                // 计算收发CAN ID
                uint sendCanId = SendCanIdBase + (channelNum - 1) * SendCanIdStep;
                uint receiveCanId = ReceiveCanIdBase + (channelNum - 1) * ReceiveCanIdStep;

                // 构造8字节指令，Byte3控制自动校准：1开启，0关闭
                byte[] data = new byte[8];
                data[3] = autoCalEnable ? (byte)0x01 : (byte)0x00;
                // 其余字节默认0

                string channelKey = CANManager.GetChannelKey(_equipment.DeviceIndex, _equipment.CanIndex);

                for (int retry = 0; retry < MaxRetryCount; retry++)
                {
                    // 发送CAN帧
                    CANManager.Instance.SendCommand(
                        _equipment.DeviceIndex,
                        _equipment.CanIndex,
                        sendCanId,
                        data);

                    // 等待应答
                    var response = await CANManager.Instance.ReceiveFrameAsync(channelKey, receiveCanId, FrameTimeoutMs);

                    // 收到应答 且 数据完全匹配 → 成功退出
                    if (response.data != null && data.SequenceEqual(response.data))
                    {
                        return true;
                    }

                    // 不匹配 / 无应答，延时后重试（最后一次不用等）
                    if (retry != MaxRetryCount - 1)
                    {
                        await Task.Delay(RetryIntervalMs);
                    }
                }

                // 全部重试用完，应答校验失败
                return false;
            }
            catch (Exception ex)
            {
                // 带上内部异常堆栈，方便排查
                throw new Exception($"发送步参数指令12YCC失败: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// 发送停机指令22YCC
        /// </summary>
        public async Task<bool> StopDeviceAsync()
        {
            try
            {
                // 通道号 (从标题中提取，如"通道1" -> 1)
                uint channelNum = Convert.ToUInt32(_title.Substring(_title.Length - 1, 1));
                //发送CANID
                uint sendCanId = 0x220CC + (channelNum - 1) * 0x100;
                //接收CANID
                uint receiveCanId = 0x2CC20 + (channelNum - 1) * 0x01;

                // 构造数据
                byte[] data = new byte[8];
                data[0] = 0x00;
                data[1] = 0x00;
                data[2] = 0x00;
                data[3] = 0x00;
                data[4] = 0x00;
                data[5] = 0x00;
                data[6] = 0x00;
                data[7] = 0x00;

                // 构造通道键
                string channelKey = CANManager.GetChannelKey(_equipment.DeviceIndex, _equipment.CanIndex);

                int number = 0;
                while (number < 5)
                {
                    CANManager.Instance.SendCommand
                    (
                        _equipment.DeviceIndex,
                        _equipment.CanIndex,
                        sendCanId,
                        data
                    );

                    var response = await CANManager.Instance.ReceiveFrameAsync(channelKey, receiveCanId, 50);

                    if (response.data != null)
                    {
                        // 验证数据是否写入
                        if (!data.SequenceEqual(response.data))
                        {
                            number++;
                        }
                        else
                        {
                            break;
                        }
                    }
                    else
                    {
                        number++;
                    }

                    await Task.Delay(50);
                }

                return true;
            }
            catch (Exception ex)
            {
                throw new Exception($"发送停机指令22YCC失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 发送停机指令2AXCC
        /// </summary>
        public async Task<bool> ACStopDeviceAsync()
        {
            try
            {
                // 通道号 (从标题中提取，如"通道1" -> 1)
                uint channelNum = Convert.ToUInt32(_title.Substring(_title.Length - 1, 1));
                //发送CANID
                uint sendCanId = 0x2A0CC + (channelNum - 1) * 0x100;
                //接收CANID
                uint receiveCanId = 0x2CCA0 + (channelNum - 1) * 0x01;

                // 构造数据
                byte[] data = new byte[8];
                data[0] = 0x00;
                data[1] = 0x00;
                data[2] = 0x00;
                data[3] = 0x00;
                data[4] = 0x00;
                data[5] = 0x00;
                data[6] = 0x00;
                data[7] = 0x00;

                // 构造通道键
                string channelKey = CANManager.GetChannelKey(_equipment.DeviceIndex, _equipment.CanIndex);

                int number = 0;
                while (number < 5)
                {
                    CANManager.Instance.SendCommand
                    (
                        _equipment.DeviceIndex,
                        _equipment.CanIndex,
                        sendCanId,
                        data
                    );

                    var response = await CANManager.Instance.ReceiveFrameAsync(channelKey, receiveCanId, 50);

                    if (response.data != null)
                    {
                        // 验证数据是否写入
                        if (!data.SequenceEqual(response.data))
                        {
                            number++;
                        }
                        else
                        {
                            break;
                        }
                    }
                    else
                    {
                        number++;
                    }

                    await Task.Delay(50);
                }

                return true;
            }
            catch (Exception ex)
            {
                throw new Exception($"发送停机指令2AXCC失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 从标题解析通道号，支持格式：交流A柜-通道AC1/DC1、交流A柜-通道DC2
        /// 提取 AC/DC 后面的数字作为通道号
        /// </summary>
        private static bool TryParseChannelNumber(string title, out uint channelNum)
        {
            channelNum = 0;
            if (string.IsNullOrWhiteSpace(title))
                return false;

            // 正则：匹配 通道AC数字 或者 通道DC数字
            var match = System.Text.RegularExpressions.Regex.Match(title, @"通道(?:AC|DC)(\d+)");
            if (!match.Success)
                return false;

            return uint.TryParse(match.Groups[1].Value, out channelNum) && channelNum > 0;
        }
    }
}