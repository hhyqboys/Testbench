using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Testbench.Model
{
    /// <summary>
    /// 运行模式。
    /// </summary>
    public enum RunMode
    {
        /// <summary>拖行模式：电机按设定线速度驱动滚筒转动。</summary>
        Towing = 0,

        /// <summary>被拖行模式：摩托车后轮摩擦驱动滚筒，电机施加恒定阻力矩。</summary>
        Dragging = 1
    }

    public class AppConfig
    {
        /// <summary>配置结构版本，用于老配置迁移。</summary>
        public int ConfigVersion { get; set; }

        public SerialConfig Serial { get; set; } = new SerialConfig();
        public RollerConfig Roller { get; set; } = new RollerConfig();
        public MotorConfig Motor { get; set; } = new MotorConfig();
        public DriveConfig Drive { get; set; } = new DriveConfig();
        public SafetyConfig Safety { get; set; } = new SafetyConfig();
        public UiConfig Ui { get; set; } = new UiConfig();

        /// <summary>工况设定（运行模式 / 目标车速 / 阻力矩），随配置一起持久化。</summary>
        public WorkConfig Work { get; set; } = new WorkConfig();

        [JsonIgnore]
        public static string ConfigDirectory =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Testbench");

        [JsonIgnore]
        public static string ConfigPath => Path.Combine(ConfigDirectory, "config.json");

        private static readonly JsonSerializerOptions ReadOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            Converters = { new JsonStringEnumConverter() }
        };

        private static readonly JsonSerializerOptions WriteOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            Converters = { new JsonStringEnumConverter() }
        };

        public static AppConfig Load()
        {
            try
            {
                if (File.Exists(ConfigPath))
                {
                    string json = File.ReadAllText(ConfigPath);
                    var cfg = JsonSerializer.Deserialize<AppConfig>(json, ReadOptions);
                    if (cfg != null)
                    {
                        cfg.Normalize();
                        return cfg;
                    }
                }
            }
            catch
            {
                // 配置损坏时回落到默认值，避免程序无法启动。
            }

            var def = new AppConfig();
            def.Normalize();
            try { def.Save(); } catch { }
            return def;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(ConfigDirectory);
                string tmp = ConfigPath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(this, WriteOptions));
                File.Copy(tmp, ConfigPath, true);
                File.Delete(tmp);
            }
            catch
            {
                // 配置保存失败不影响主流程。
            }
        }

        private void Normalize()
        {
            Serial ??= new SerialConfig();
            Roller ??= new RollerConfig();
            Motor ??= new MotorConfig();
            Drive ??= new DriveConfig();
            Safety ??= new SafetyConfig();
            Ui ??= new UiConfig();
            Work ??= new WorkConfig();

            // 旧版本配置（电机参数还是占位的 1kW/3000rpm）升级为新电机样本默认值，只做一次。
            if (ConfigVersion < 3)
            {
                bool legacyMotor = Math.Abs(Motor.RatedPowerKw - 1.0) < 0.001
                                   && Math.Abs(Motor.RatedSpeedRpm - 3000) < 0.5
                                   && Motor.RatedTorqueNm < 0.01;
                if (legacyMotor || string.IsNullOrWhiteSpace(Motor.Model))
                {
                    Motor.Model = "ISMG1-12D20CD-A334FA";
                    Motor.RatedPowerKw = 12.5;
                    Motor.RatedSpeedRpm = 2000;
                    Motor.RatedTorqueNm = 60;
                    Motor.RatedCurrentA = 20.8;
                }

                ConfigVersion = 3;
            }

            // v4：控制字寄存器曾被误写成 0x0D8B，驱动器对该地址一律回异常码 0x02（非法数据地址），
            // 表现为“使能指令下发失败”、两个模式都无法正反转。统一纠正回现场已验证的 0x0D0B。
            if (ConfigVersion < 4)
            {
                if (Drive.ControlWordRegister == 0x0D8B) Drive.ControlWordRegister = 0x0D0B;
                ConfigVersion = 4;
            }

            // v5：按 SV630P 手册纠正给定地址。
            //   速度给定 H31.09 = 0x3109（32 位，0.001 rpm，正负号即方向）
            //   转矩给定 H31.11 = 0x310B（32 位，0.001%）
            //   0x0602 是“速度指令选择”（4=通讯给定），不是方向寄存器，方向改用给定值正负号
            //   H0d 组没有控制字，使能改由现场 DI 或 H31.00(0x3100) 的 VDI 位控制
            if (ConfigVersion < 5)
            {
                if (Drive.SpeedSetRegister == 0x4604 || Drive.SpeedSetRegister == 0)
                {
                    Drive.SpeedSetRegister = 0x3109;
                    Drive.SpeedSetIs32Bit = true;
                    Drive.SpeedSetUnitRpm = 0.001;
                }
                if (Drive.TorqueSetRegister == 0x3111 || Drive.TorqueSetRegister == 0)
                    Drive.TorqueSetRegister = 0x310B;
                if (Drive.LegacyDirectionRegister == 0x0602) Drive.LegacyDirectionRegister = 0;
                if (Drive.ControlWordRegister == 0x0D0B) Drive.ControlWordRegister = 0x3100;
                if (string.IsNullOrWhiteSpace(Drive.EnableMode)) Drive.EnableMode = "DI";
                ConfigVersion = 5;
            }

            // v6：现场驱动器是汇川 IS650PT032IUX-B（中大功率 IS620 体系），不是 SV630P。
            //   SV630P 的通讯给定地址 0x3109（速度）/0x310B（转矩）在 IS650 上读写均回 0x04（非法地址），
            //   上位机"下发成功"其实一个字节都没进驱动器，表现为使能后正反转全无反应。
            //   改用驱动器自身的数字给定参数：
            //     速度 H06.03（16 位有符号，1 rpm，±6000）+ H06.02 = 0
            //     转矩 H07.03（16 位有符号，0.1%，±3000）+ H07.02 = 0
            if (ConfigVersion < 6)
            {
                if (Drive.SpeedSetRegister == 0x3109 || Drive.SpeedSetRegister == 0)
                {
                    Drive.SpeedSetRegister = 0x0603;
                    Drive.SpeedSetIs32Bit = false;
                    Drive.SpeedSetUnitRpm = 1.0;
                    Drive.SpeedSourceCommValue = 0;
                }
                if (Drive.TorqueSetRegister == 0x310B || Drive.TorqueSetRegister == 0)
                {
                    Drive.TorqueSetRegister = 0x0703;
                    Drive.TorqueSetIs32Bit = false;
                    Drive.TorqueSetUnitPercent = 10.0;
                    Drive.TorqueSourceCommValue = 0;
                }
                ConfigVersion = 6;
            }

            // v7：修正转矩给定单位换算。H07.03 单位是 0.1%，1% 对应 10 个计数，
            //   之前填 100 导致给定被放大 10 倍：界面设 4 N·m（8%）实际下发 80%，
            //   现场表现为"给定 -0.7 N·m，实测输出 -7.1 N·m 还一路爬"。
            if (ConfigVersion < 7)
            {
                if (Math.Abs(Drive.TorqueSetUnitPercent - 100.0) < 0.01) Drive.TorqueSetUnitPercent = 10.0;
                ConfigVersion = 7;
            }

            // v9：现场电机按实测规格统一更正为 12.5 kW / 2000 rpm / 60 N·m。
            //   旧默认 10.5 kW / 50 N·m 会让转矩百分比换算偏大（60 N·m 的 100% 被当成 50 N·m 下发）。
            if (ConfigVersion < 9)
            {
                Motor.RatedPowerKw = 12.5;
                Motor.RatedSpeedRpm = 2000;
                Motor.RatedTorqueNm = 60;
                ConfigVersion = 9;
            }

            if (Work.TargetSpeedKmh < 0 || Work.TargetSpeedKmh > 300) Work.TargetSpeedKmh = 30;
            if (Work.DragTorqueNm < 0 || Work.DragTorqueNm > 300) Work.DragTorqueNm = 2;
            if (Work.TorqueRampStepNm < 0 || Work.TorqueRampStepNm > 50) Work.TorqueRampStepNm = 0.5;
            if (Work.TorqueRampIntervalMs < 100 || Work.TorqueRampIntervalMs > 5000) Work.TorqueRampIntervalMs = 500;

            if (Roller.DiameterMm < 20 || Roller.DiameterMm > 2000) Roller.DiameterMm = 250;
            if (Serial.Baudrate <= 0) Serial.Baudrate = 57600;
            if (Drive.SlaveId < 1 || Drive.SlaveId > 247) Drive.SlaveId = 1;
            if (Drive.VdiEnableParamRegister <= 0) Drive.VdiEnableParamRegister = 0x0C09;
            if (Drive.PollIntervalMs < 50) Drive.PollIntervalMs = 200;
            if (Drive.TimeoutMs < 50) Drive.TimeoutMs = 150;
            if (Drive.Retries < 0) Drive.Retries = 2;
            if (Motor.RatedSpeedRpm <= 0) Motor.RatedSpeedRpm = 2000;
            if (Motor.RatedPowerKw <= 0) Motor.RatedPowerKw = 12.5;
            if (Motor.RatedTorqueNm < 0) Motor.RatedTorqueNm = 0;
            if (Safety.MaxSpeedKmh <= 0) Safety.MaxSpeedKmh = 120;
            if (Safety.DirectionSwitchSpeedRpm <= 0) Safety.DirectionSwitchSpeedRpm = 5;
            if (Safety.DirectionSwitchTimeoutMs < 1000) Safety.DirectionSwitchTimeoutMs = 15000;
            if (Safety.DragDirectionMinRpm <= 0) Safety.DragDirectionMinRpm = 50;
            if (Safety.DragDirectionHoldMs < 100) Safety.DragDirectionHoldMs = 1000;
            if (Drive.FlycarShieldRegister <= 0) Drive.FlycarShieldRegister = 0x0A0C;
            if (Drive.FaultCodeRegister <= 0) Drive.FaultCodeRegister = 0x0B22;
            if (Safety.BusVoltageRegister <= 0) Safety.BusVoltageRegister = 0x0B1A;
            if (Safety.BusVoltageScale <= 0) Safety.BusVoltageScale = 0.1;
            if (Safety.BusOverVoltageVolt < 600) Safety.BusOverVoltageVolt = 700;
            if (Safety.BusVoltagePollEvery < 1) Safety.BusVoltagePollEvery = 3;
            if (Safety.SpeedSurgeRpmPerSec < 200) Safety.SpeedSurgeRpmPerSec = 1500;
            if (Safety.SpeedSurgeWindowMs < 100) Safety.SpeedSurgeWindowMs = 400;
            if (Safety.EmergencySpeedKmh < 20) Safety.EmergencySpeedKmh = 90;
        }
    }

    public class SerialConfig
    {
        /// <summary>上次使用的串口，例如 COM3。</summary>
        public string PortName { get; set; } = "";
        public int Baudrate { get; set; } = 57600;
        public int DataBits { get; set; } = 8;
        public int StopBits { get; set; } = 1;
    }

    public class RollerConfig
    {
        /// <summary>滚筒直径，单位 mm，默认 250mm。</summary>
        public double DiameterMm { get; set; } = 250.0;
    }

    /// <summary>
    /// 工况设定：上次使用的运行模式与设定值，启动时自动恢复。
    /// </summary>
    public class WorkConfig
    {
        /// <summary>运行模式：Towing 拖行 / Dragging 被拖行。</summary>
        public RunMode Mode { get; set; } = RunMode.Towing;

        /// <summary>拖行模式的目标线速度，单位 km/h。</summary>
        public double TargetSpeedKmh { get; set; } = 30.0;

        /// <summary>被拖行模式的阻力矩，单位 N·m。</summary>
        public double DragTorqueNm { get; set; } = 2.0;

        /// <summary>阻力矩阶梯步长，单位 N·m；每个阶梯周期变化这么多，0 表示不做阶梯、直接阶跃。</summary>
        public double TorqueRampStepNm { get; set; } = 0.5;

        /// <summary>阻力矩阶梯周期，单位 ms（默认 500）。</summary>
        public int TorqueRampIntervalMs { get; set; } = 500;
    }

    public class MotorConfig
    {
        /// <summary>出厂默认电机型号。</summary>
        public const string DefaultModel = "ISMG1-12D20CD-A334FA";

        /// <summary>电机型号（仅作标识，不影响控制）。</summary>
        public string Model { get; set; } = DefaultModel;

        /// <summary>电机额定功率 kW，用于由额定转矩换算机械功率。</summary>
        public double RatedPowerKw { get; set; } = 12.5;

        /// <summary>电机额定转速 rpm。</summary>
        public double RatedSpeedRpm { get; set; } = 2000.0;

        /// <summary>电机额定转矩 N·m；填 0 表示由额定功率 / 额定转速自动计算。</summary>
        public double RatedTorqueNm { get; set; } = 60.0;

        /// <summary>额定电流 A（样本值，仅作参考）。</summary>
        public double RatedCurrentA { get; set; } = 20.8;

        /// <summary>生效的额定转矩。</summary>
        [JsonIgnore]
        public double EffectiveRatedTorqueNm =>
            RatedTorqueNm > 0.01
                ? RatedTorqueNm
                : (RatedSpeedRpm > 0.01 ? 9550.0 * RatedPowerKw / RatedSpeedRpm : 0.0);
    }

    /// <summary>
    /// 伺服驱动器寄存器映射。全部可在 config.json / 高级设置中修改，换机型不必重新编译。
    /// 地址书写方式与汇川 Hxx.yy 一致：H0B.00 → 0x0B00。
    /// </summary>
    public class DriveConfig
    {
        public int SlaveId { get; set; } = 1;

        // ---------- 使能 ----------
        // 驱动器没有“控制字”这种寄存器（H0d 组只有软件复位/故障复位/急停等）。
        // 使能只能走两条路：
        //   DI  —— 现场物理 S-ON 开关给使能，程序只下发速度/转矩给定（默认，不改驱动器参数）；
        //   VDI —— 通信给定虚拟 DI：需先 H0C.09=1、H17.xx=1（伺服使能）、断电重启，
        //          之后程序写 H31.00（0x3100）的对应 bit 才能启停。
        public string EnableMode { get; set; } = "DI";
        /// <summary>VDI 模式下“伺服使能”对应的位掩码，bit0 = VDI1。</summary>
        public int VdiEnableBit { get; set; } = 0x0001;

        /// <summary>H0C.09 通信 VDI 使能（1=使能）。通讯使能前必须先置 1，且驱动器需断电重启。</summary>
        public int VdiEnableParamRegister { get; set; } = 0x0C09;
        /// <summary>VDI 模式下的通讯给定 VDI 寄存器 H31.00。</summary>
        public int ControlWordRegister { get; set; } = 0x3100;

        // ---------- 速度给定 H06.03 速度指令键盘（数字）设定值（16 位有符号，1 rpm，正负号即方向） ----------
        // 现场为汇川 IS650PT032IUX-B：SV630P 的 0x3109 通讯给定在 IS650 上回 0x04（非法地址），
        // 实测 H06.03 可用且立即生效。
        public int SpeedSetRegister { get; set; } = 0x0603;
        public bool SpeedSetIs32Bit { get; set; } = false;
        /// <summary>每个计数对应的转速 rpm。</summary>
        public double SpeedSetUnitRpm { get; set; } = 1.0;
        /// <summary>速度指令选择 H06.02，0=主速度指令 A 来源（即 H06.03 数字给定）。</summary>
        public int SpeedSourceRegister { get; set; } = 0x0602;
        public int SpeedSourceCommValue { get; set; } = 0;

        // ---------- 实时反馈 ----------
        /// <summary>反馈寄存器块起始地址，默认 H0B.00（实际电机转速）。</summary>
        public int FeedbackStartRegister { get; set; } = 0x0B00;
        /// <summary>一次读取的寄存器个数，默认 3 个：0B00 转速、0B01 速度指令、0B02 转矩。</summary>
        public int FeedbackRegisterCount { get; set; } = 3;
        /// <summary>转速在反馈块中的起始下标。</summary>
        public int SpeedFeedbackIndex { get; set; } = 0;
        /// <summary>转矩在反馈块中的起始下标。</summary>
        public int TorqueFeedbackIndex { get; set; } = 2;
        /// <summary>转速反馈：每个计数对应的 rpm。</summary>
        public double SpeedFeedbackScale { get; set; } = 1.0;
        /// <summary>转矩反馈：每个计数对应的百分比（0.1% 分辨率时填 0.1）。</summary>
        public double TorqueFeedbackScale { get; set; } = 0.1;
        public bool SpeedFeedbackIs32Bit { get; set; } = false;
        public bool TorqueFeedbackIs32Bit { get; set; } = false;

        // ---------- 转矩给定（被拖行模式） ----------
        /// <summary>H07.03 转矩指令键盘（数字）设定值（16 位有符号，0.1%，±3000）。</summary>
        public int TorqueSetRegister { get; set; } = 0x0703;
        public bool TorqueSetIs32Bit { get; set; } = false;
        /// <summary>每个单位（1%）对应的计数。H07.03 为 0.1% 分辨率，故填 10。</summary>
        public double TorqueSetUnitPercent { get; set; } = 10.0;
        /// <summary>32 位参数低字是否在前（H0C.28=1 时低字在前）。</summary>
        public bool LowWordFirst { get; set; } = true;

        // ---------- 控制模式切换 ----------
        /// <summary>切换模式前是否自动写控制模式/转矩来源参数。</summary>
        public bool AutoSwitchMode { get; set; } = true;
        public int ControlModeRegister { get; set; } = 0x0200;   // H02.00 控制模式选择
        public int SpeedModeValue { get; set; } = 0;             // 0-速度模式
        public int TorqueModeValue { get; set; } = 2;            // 2-转矩模式
        public int TorqueSourceRegister { get; set; } = 0x0702;  // H07.02 转矩指令选择
        public int TorqueSourceCommValue { get; set; } = 0;      // 0-主转矩指令 A 来源（H07.03 数字给定）
        public int SpeedLimitPositiveRegister { get; set; } = 0x0713; // H07.19 转矩模式正向速度限制
        public int SpeedLimitNegativeRegister { get; set; } = 0x0714; // H07.20 转矩模式负向速度限制

        /// <summary>
        /// 进入转矩模式前是否自动屏蔽飞车故障（Er.234）。
        /// 被拖行工况下转矩方向与转速方向天然相反，IS650P 手册 Er.234 条目 NOTE 明确要求 H0A-12=0。
        /// </summary>
        public bool ShieldFlycarInTorqueMode { get; set; } = true;
        /// <summary>飞车检测选择寄存器 H0A.12（IS650P：0=屏蔽飞车故障，1=使能检测）。</summary>
        public int FlycarShieldRegister { get; set; } = 0x0A0C;
        /// <summary>写入飞车检测寄存器的值：0=屏蔽。</summary>
        public int FlycarShieldValue { get; set; } = 0;

        /// <summary>方向寄存器：SV630P 没有这种寄存器（0x0602 是速度指令选择），方向用给定值的正负号表示，故默认 0=不写。</summary>
        public int LegacyDirectionRegister { get; set; } = 0;
        public int ForwardDirectionValue { get; set; } = 0;
        public int ReverseDirectionValue { get; set; } = 1;

        /// <summary>故障复位寄存器 H0D.01。</summary>
        public int FaultResetRegister { get; set; } = 0x0D01;
        /// <summary>故障码监视 H0b.34（0 表示无故障，非 0 时驱动器拒绝励磁）。</summary>
        public int FaultCodeRegister { get; set; } = 0x0B22;

        // ---------- 通讯 ----------
        public int PollIntervalMs { get; set; } = 200;
        public int TimeoutMs { get; set; } = 150;
        public int Retries { get; set; } = 2;
        /// <summary>报文日志是否记录轮询帧。保留字段：当前 Data-*.txt 始终记录全部收发帧，便于事后排查。</summary>
        public bool LogPollingFrames { get; set; } = true;
    }

    public class SafetyConfig
    {
        /// <summary>超速保护阈值，单位 km/h，超过后自动撤销使能。</summary>
        public double MaxSpeedKmh { get; set; } = 120.0;
        /// <summary>被拖行模式下阻力矩方向：-1 与转向相反（默认），1 与转向相同。</summary>
        public int DragTorqueSign { get; set; } = -1;
        /// <summary>被测转速低于该值时按正向施加阻力矩，避免零点抖动。</summary>
        public double DragZeroSpeedRpm { get; set; } = 1.0;
        /// <summary>
        /// 阻力矩方向锁定：实测转速必须持续超过 DragDirectionHoldMs，
        /// 且绝对值大于 DragDirectionMinRpm，才允许翻转阻力矩方向。
        /// 否则滚筒在 0 附近抖动时给定符号会反复翻转，转矩来回爬。
        /// </summary>
        public double DragDirectionMinRpm { get; set; } = 50.0;
        /// <summary>阻力矩方向翻转的持续确认时间，单位 ms。</summary>
        public int DragDirectionHoldMs { get; set; } = 1000;

        // ---------- 母线过压保护（被拖行 / 回馈工况必看） ----------
        /// <summary>母线电压监视寄存器 H0b.26，单位 0.1 V。</summary>
        public int BusVoltageRegister { get; set; } = 0x0B1A;
        /// <summary>母线电压系数：寄存器值 × 该系数 = V。</summary>
        public double BusVoltageScale { get; set; } = 0.1;
        /// <summary>母线过压预警阈值（V）。超过即把转矩给定压到 0，避免撞上 Er.400（760 V 跳闸）。</summary>
        public double BusOverVoltageVolt { get; set; } = 700.0;
        /// <summary>每隔多少次轮询读一次母线电压（降低串口占用）。</summary>
        public int BusVoltagePollEvery { get; set; } = 3;

        // ---------- 转速突变保护（被拖行时负载突然消失 → 滚筒飞转） ----------
        /// <summary>
        /// 转速上升速率阈值，单位 rpm/s。被拖行模式下滚筒带着电机飞转，
        /// 外部负载突然脱开时转速会直线上升，超过该速率即判定为失控。
        /// 按 250 mm 滚筒、正常拖行加速约 300~600 rpm/s 估算，留两倍余量。
        /// </summary>
        public double SpeedSurgeRpmPerSec { get; set; } = 1500.0;
        /// <summary>判定转速突变所用的观察窗口，单位 ms。窗口越短响应越快，但易受采样噪声影响。</summary>
        public int SpeedSurgeWindowMs { get; set; } = 400;
        /// <summary>
        /// 紧急速度上限（km/h）。低于常规超速阈值，作为突变检测失灵时的兜底，
        /// 超过即立即切断转矩并撤销使能。默认 90（电机限速 2546 rpm ≈ 120 km/h 的 75%）。
        /// </summary>
        public double EmergencySpeedKmh { get; set; } = 90.0;

        /// <summary>换向前判定“已停转”的转速阈值，实测转速低于该值才允许切换方向。</summary>
        public double DirectionSwitchSpeedRpm { get; set; } = 5.0;
        /// <summary>换向减速的最长等待时间，超时则放弃本次切换。</summary>
        public int DirectionSwitchTimeoutMs { get; set; } = 15000;
    }

    public class UiConfig
    {
        /// <summary>仅显示控制报文（隐藏轮询帧）。</summary>
        public bool ControlFramesOnly { get; set; } = true;
        public bool Simulation { get; set; } = false;

        /// <summary>
        /// 强制软件渲染。部分工控机 / 远程桌面下 WPF 硬件加速会整窗白屏，
        /// 把这里改成 true 重启即可绕过（绘图变慢一点，但界面正常）。
        /// </summary>
        public bool SoftwareRendering { get; set; } = false;

        public double WindowWidth { get; set; } = 1320;
        public double WindowHeight { get; set; } = 860;
    }
}
