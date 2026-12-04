using Serilog;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Testbench.Adapter;
using Testbench.Model;

namespace Testbench.ViewModels
{
    /// <summary>
    /// 试验台主视图模型：通讯、模式控制、实时量测与配置。
    /// </summary>
    public class OperationViewModel : ViewModel, IDisposable
    {
        private const int TREND_CAPACITY = 120;

        private static readonly Brush InfoBrush = new SolidColorBrush(Color.FromRgb(0x6B, 0x76, 0x88));
        private static readonly Brush OkBrush = new SolidColorBrush(Color.FromRgb(0x12, 0xB7, 0x6A));
        private static readonly Brush WarnBrush = new SolidColorBrush(Color.FromRgb(0xF7, 0x90, 0x09));
        private static readonly Brush ErrorBrush = new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D));

        private readonly SerialPortAdapter _serial = new SerialPortAdapter();
        private readonly Random _random = new Random();

        private CancellationTokenSource? _loopCts;
        private Task? _pollTask;
        private Task? _controlTask;

        private bool _pollingTransaction;
        private bool _tripped;
        private int _tick;
        private double _simRpm;
        private double _simPhase;

        private long _commOk;
        private long _commFail;

        private int _direction;

        /// <summary>换向减速过程中为 true，控制循环暂停下发速度，避免与减速指令打架。</summary>
        private volatile bool _switchingDirection;
        /// <summary>临时速度指令覆盖值（换向减速时置 0）。</summary>
        private volatile bool _speedOverrideActive;

        public AppConfig Config { get; }

        // ==================== 连接 ====================
        public ObservableCollection<string> DevInfos { get; } = new ObservableCollection<string>();

        private string? _selectedPort;
        public string? SelectedPort
        {
            get => _selectedPort;
            set
            {
                if (SetField(ref _selectedPort, value) && !string.IsNullOrWhiteSpace(value))
                {
                    Config.Serial.PortName = value!;
                    SaveConfig();
                }
            }
        }

        private bool _isConnected;
        public bool IsConnected
        {
            get => _isConnected;
            private set
            {
                if (SetField(ref _isConnected, value))
                {
                    OnPropertyChanged(nameof(ConnectionText));
                    OnPropertyChanged(nameof(ConnectionBrush));
                    OnPropertyChanged(nameof(CanOperate));
                }
            }
        }

        public string ConnectionText => IsConnected ? $"已连接 {SelectedPort}" : "未连接";
        public Brush ConnectionBrush => IsConnected ? OkBrush : InfoBrush;
        public bool CanOperate => IsConnected || Config.Ui.Simulation;

        // ==================== 状态 ====================
        private string _statusMessage = "就绪";
        public string StatusMessage
        {
            get => _statusMessage;
            private set => SetField(ref _statusMessage, value);
        }

        private Brush _statusBrush = InfoBrush;
        public Brush StatusBrush
        {
            get => _statusBrush;
            private set => SetField(ref _statusBrush, value);
        }

        private bool _isEnabled;
        public bool IsEnabled
        {
            get => _isEnabled;
            private set
            {
                if (SetField(ref _isEnabled, value))
                {
                    OnPropertyChanged(nameof(EnableButtonText));
                    OnPropertyChanged(nameof(EnableButtonBrush));
                    OnPropertyChanged(nameof(DirectionText));
                }
            }
        }

        public string EnableButtonText => IsEnabled ? "去使能" : "使能";
        public Brush EnableButtonBrush => IsEnabled
            ? new SolidColorBrush(Color.FromRgb(0xF7, 0x90, 0x09))
            : new SolidColorBrush(Color.FromRgb(0x12, 0xB7, 0x6A));

        // ==================== 模式 ====================
        private RunMode _mode = RunMode.Towing;
        public RunMode Mode
        {
            get => _mode;
            set
            {
                if (SetField(ref _mode, value))
                {
                    OnPropertyChanged(nameof(IsTowing));
                    OnPropertyChanged(nameof(IsDragging));
                    OnPropertyChanged(nameof(ModeDescription));
                    OnPropertyChanged(nameof(DragPanelVisibility));
                    OnPropertyChanged(nameof(SpeedPanelVisibility));
                    OnPropertyChanged(nameof(IsTowingMode));
                    OnPropertyChanged(nameof(SetpointsHint));

                    Config.Work.Mode = value;
                    SaveConfig();

                    if (IsEnabled && IsConnected && !Simulation)
                    {
                        _ = ReapplyModeAsync();
                    }
                }
            }
        }

        public bool IsTowing
        {
            get => Mode == RunMode.Towing;
            set { if (value) Mode = RunMode.Towing; }
        }

        public bool IsDragging
        {
            get => Mode == RunMode.Dragging;
            set { if (value) Mode = RunMode.Dragging; }
        }

        public string ModeDescription => Mode == RunMode.Towing
            ? "拖行：电机驱动滚筒，按设定线速度匀速转动，模拟车轮被滚筒带动。"
            : "被拖行：摩托车后轮摩擦驱动滚筒，电机施加恒定阻力矩，反向拖拽车轮。";

        public Visibility DragPanelVisibility => Mode == RunMode.Dragging ? Visibility.Visible : Visibility.Collapsed;
        public Visibility SpeedPanelVisibility => Mode == RunMode.Towing ? Visibility.Visible : Visibility.Collapsed;

        public bool IsTowingMode => Mode == RunMode.Towing;

        /// <summary>工况设定卡片的说明文字，随模式切换。</summary>
        public string SetpointsHint => Mode == RunMode.Towing
            ? "按线速度设定，无需换算转速"
            : "按阻力矩设定，转速由车轮决定";

        /// <summary>状态栏显示当前转向，便于确认换向结果。</summary>
        public string DirectionText => !IsEnabled
            ? "待机"
            : (_direction == 2 ? "反转" : _direction == 1 ? "正转" : "使能");

        // ==================== 设定值 ====================
        private double _targetSpeedKmh = 30;
        public double TargetSpeedKmh
        {
            get => _targetSpeedKmh;
            set
            {
                if (SetField(ref _targetSpeedKmh, Math.Round(Math.Max(0, value), 1)))
                {
                    Config.Work.TargetSpeedKmh = _targetSpeedKmh;
                    OnPropertyChanged(nameof(TargetSpeedRpm));
                }
            }
        }

        public double TargetSpeedRpm => RollerMath.KmhToRpm(TargetSpeedKmh, RollerDiameterMm);

        private double _rollerDiameterMm;
        public double RollerDiameterMm
        {
            get => _rollerDiameterMm;
            set
            {
                if (SetField(ref _rollerDiameterMm, value))
                {
                    Config.Roller.DiameterMm = value;
                    OnPropertyChanged(nameof(RollerCircumferenceMm));
                    OnPropertyChanged(nameof(TargetSpeedRpm));
                }
            }
        }

        public double RollerCircumferenceMm => RollerMath.CircumferenceMeters(RollerDiameterMm) * 1000.0;

        private double _dragTorqueNm = 2;
        public double DragTorqueNm
        {
            get => _dragTorqueNm;
            set
            {
                if (SetField(ref _dragTorqueNm, Math.Round(value, 2)))
                {
                    Config.Work.DragTorqueNm = _dragTorqueNm;
                    OnPropertyChanged(nameof(DragTorquePercent));
                    OnPropertyChanged(nameof(EffectiveRatedTorqueNm));
                }
            }
        }

        public double DragTorquePercent => RollerMath.NmToPercent(DragTorqueNm, EffectiveRatedTorqueNm);

        // ---------- 阻力矩阶梯（斜坡给定） ----------
        private readonly object _torqueRampLock = new();
        private double _torqueCmdPercent;
        private long _lastTorqueStepTick;

        /// <summary>已锁定的阻力矩方向（+1/-1），0 表示尚未锁定。锁定后不会随瞬时转速抖动翻转。</summary>
        private int _torqueSignLocked;
        /// <summary>方向翻转的待确认起始时刻（TickCount64），0 表示当前没有待确认的翻转。</summary>
        private long _torqueSignPendingTick;

        // ---------- 母线过压保护 ----------
        /// <summary>母线过压标志：为 true 时转矩给定强制归零，留出余量防止撞 Er.400（760 V 跳闸）。</summary>
        private volatile bool _busOverVoltage;
        private int _busPollCounter;
        private double _busVoltageVolts;

        /// <summary>最近一次读到的母线电压（V）。</summary>
        public string BusVoltageText => _busVoltageVolts > 1 ? $"{_busVoltageVolts:F0} V" : "—";

        /// <summary>
        /// 母线过压软保护阈值（V）。被拖行回馈工况下，母线顶到该值先把转矩给定压到 0，
        /// 回落到阈值 -20 V 以下才恢复出力。驱动器 Er.400 的硬件判据是 760 V，不可改。
        /// </summary>
        public double BusOverVoltageVolt
        {
            get => Config.Safety.BusOverVoltageVolt;
            set
            {
                double v = Math.Round(value);
                if (v < 600) v = 600;
                if (v > 760) v = 760;
                if (Math.Abs(Config.Safety.BusOverVoltageVolt - v) < 0.01) return;

                Config.Safety.BusOverVoltageVolt = v;
                OnPropertyChanged();
                Log.Information("母线过压软保护阈值改为 {V:F0} V", v);
                CheckBusVoltage();
                SaveConfig();
            }
        }

        // ==================== 电机实时监测（驱动器内部量） ====================
        private double _monCurrentA;
        private int _monTempC;
        private int _monLoadPercent;
        private int _monDi;
        private int _monDo;
        private int _monFaultCode;
        private int _monSpeedCmdRpm;
        private int _monTick;

        public string MonitorCurrentText => $"{_monCurrentA:F1} A";

        public string MonitorTempText => _monTempC == 0 ? "—" : $"{_monTempC} ℃";

        public string MonitorLoadText => $"{_monLoadPercent} %";

        public string MonitorSpeedCmdText => $"{_monSpeedCmdRpm} rpm";

        public string MonitorDiText => DiDoText(_monDi);

        public string MonitorDoText => DiDoText(_monDo);

        public string MonitorFaultText => _monFaultCode == 0 ? "无" : $"0x{_monFaultCode:X4}";

        private static string DiDoText(int bits) => $"0x{bits & 0xFFFF:X4}";

        private void SetMonitor(Action apply) => RunOnUi(apply);


        private double _torqueRampStepNm = 0.5;

        /// <summary>每个阶梯周期的步进量（N·m）；0 表示不做阶梯，直接阶跃到目标。</summary>
        public double TorqueRampStepNm
        {
            get => _torqueRampStepNm;
            set
            {
                if (SetField(ref _torqueRampStepNm, Math.Round(value, 2)))
                {
                    Config.Work.TorqueRampStepNm = _torqueRampStepNm;
                    OnPropertyChanged(nameof(TorqueRampHint));
                }
            }
        }

        /// <summary>阶梯周期，单位 ms。</summary>
        public int TorqueRampIntervalMs => Math.Max(50, Config.Work.TorqueRampIntervalMs);

        public string TorqueRampHint => _torqueRampStepNm <= 0.001
            ? "已关闭阶梯：阻力矩会直接阶跃到目标值"
            : $"每 {TorqueRampIntervalMs} ms 变化 {_torqueRampStepNm:F2} N·m，逐步逼近目标阻力矩";

        public string TorqueRampTitle => $"转矩阶梯（每 {TorqueRampIntervalMs} ms 步进）";

        /// <summary>当前实际下发的转矩百分比给定（阶梯中间值）。</summary>
        public double TorqueCommandPercent
        {
            get { lock (_torqueRampLock) { return _torqueCmdPercent; } }
        }

        /// <summary>当前转矩给定（N·m，带方向）。</summary>
        public double TorqueCommandNm => RollerMath.PercentToNm(TorqueCommandPercent, EffectiveRatedTorqueNm);

        public string TorqueCommandText => $"给定 {TorqueCommandNm:F1} N·m（{TorqueCommandPercent:F0}%）";

        /// <summary>实际参与换算的额定转矩（额定转矩填 0 时由功率 / 转速自动求取）。</summary>
        public double EffectiveRatedTorqueNm => Config.Motor.EffectiveRatedTorqueNm;

        private double _ratedPowerKw;

        private string _motorModel = "ISMG1-12D20CD-A334FA";

        /// <summary>电机型号，仅作标识与记录。</summary>
        public string MotorModel
        {
            get => _motorModel;
            set
            {
                if (SetField(ref _motorModel, value))
                {
                    Config.Motor.Model = value;
                    OnPropertyChanged(nameof(MotorSummary));
                }
            }
        }

        /// <summary>型号 + 额定电流，显示在电机参数卡片上。</summary>
        public string MotorSummary => string.IsNullOrWhiteSpace(MotorModel)
            ? ""
            : $"{MotorModel} · 额定电流 {Config.Motor.RatedCurrentA:F1} A";

        public double RatedPowerKw
        {
            get => _ratedPowerKw;
            set
            {
                if (SetField(ref _ratedPowerKw, value))
                {
                    Config.Motor.RatedPowerKw = value;
                    RaiseMotorScaleChanged();
                }
            }
        }

        private double _ratedSpeedRpm;
        public double RatedSpeedRpm
        {
            get => _ratedSpeedRpm;
            set
            {
                if (SetField(ref _ratedSpeedRpm, value))
                {
                    Config.Motor.RatedSpeedRpm = value;
                    RaiseMotorScaleChanged();
                }
            }
        }

        private double _ratedTorqueNm;
        public double RatedTorqueNm
        {
            get => _ratedTorqueNm;
            set
            {
                if (SetField(ref _ratedTorqueNm, value))
                {
                    Config.Motor.RatedTorqueNm = value;
                    RaiseMotorScaleChanged();
                }
            }
        }

        public bool IsRatedTorqueAuto => Config.Motor.RatedTorqueNm <= 0.01;

        private void RaiseMotorScaleChanged()
        {
            OnPropertyChanged(nameof(IsRatedTorqueAuto));
            OnPropertyChanged(nameof(DragTorquePercent));
            OnPropertyChanged(nameof(EffectiveRatedTorqueNm));
        }

        // ==================== 实时量测 ====================
        private double _actualSpeedRpm;
        public double ActualSpeedRpm
        {
            get => _actualSpeedRpm;
            private set => SetField(ref _actualSpeedRpm, value);
        }

        private double _actualSpeedKmh;
        public double ActualSpeedKmh
        {
            get => _actualSpeedKmh;
            private set => SetField(ref _actualSpeedKmh, value);
        }

        private double _actualTorquePercent;
        public double ActualTorquePercent
        {
            get => _actualTorquePercent;
            private set => SetField(ref _actualTorquePercent, value);
        }

        private double _actualTorqueNm;
        public double ActualTorqueNm
        {
            get => _actualTorqueNm;
            private set => SetField(ref _actualTorqueNm, value);
        }

        private double _actualPowerKw;
        public double ActualPowerKw
        {
            get => _actualPowerKw;
            private set => SetField(ref _actualPowerKw, value);
        }

        private bool _isOverSpeed;
        public bool IsOverSpeed
        {
            get => _isOverSpeed;
            private set => SetField(ref _isOverSpeed, value);
        }

        private string _commQuality = "—";
        public string CommQuality
        {
            get => _commQuality;
            private set => SetField(ref _commQuality, value);
        }

        private readonly List<double> _trendSpeed = new List<double>(TREND_CAPACITY);
        private readonly List<double> _trendTorque = new List<double>(TREND_CAPACITY);
        private readonly List<double> _trendVolt = new List<double>(TREND_CAPACITY);
        private readonly List<double> _trendCurrent = new List<double>(TREND_CAPACITY);

        private double[] _trendSpeedData = Array.Empty<double>();
        public double[] TrendSpeedData
        {
            get => _trendSpeedData;
            private set => SetField(ref _trendSpeedData, value);
        }

        private double[] _trendTorqueData = Array.Empty<double>();
        public double[] TrendTorqueData
        {
            get => _trendTorqueData;
            private set => SetField(ref _trendTorqueData, value);
        }

        private double[] _trendVoltData = Array.Empty<double>();
        public double[] TrendVoltData
        {
            get => _trendVoltData;
            private set => SetField(ref _trendVoltData, value);
        }

        private double[] _trendCurrentData = Array.Empty<double>();
        public double[] TrendCurrentData
        {
            get => _trendCurrentData;
            private set => SetField(ref _trendCurrentData, value);
        }

        // ==================== 报文日志 ====================
        public ObservableCollection<MessageItem> MessageList { get; } = new ObservableCollection<MessageItem>();

        private bool _controlFramesOnly;
        public bool ControlFramesOnly
        {
            get => _controlFramesOnly;
            set
            {
                if (SetField(ref _controlFramesOnly, value))
                {
                    Config.Ui.ControlFramesOnly = value;
                    SaveConfig();
                }
            }
        }

        private bool _simulation;
        public bool Simulation
        {
            get => _simulation;
            set
            {
                if (SetField(ref _simulation, value))
                {
                    Config.Ui.Simulation = value;
                    OnPropertyChanged(nameof(CanOperate));
                    if (value)
                    {
                        Status("模拟数据已开启：界面数据为算法生成，未连接硬件。", WarnBrush);
                        StartLoops();
                    }
                    else
                    {
                        Status("模拟数据已关闭。", InfoBrush);
                        if (!IsConnected) StopLoops();
                    }
                }
            }
        }

        // ==================== 高级设置（直接映射配置） ====================
        public int SlaveId
        {
            get => Config.Drive.SlaveId;
            set { Config.Drive.SlaveId = value; _serial.SlaveId = (byte)Math.Clamp(value, 1, 247); OnPropertyChanged(); }
        }

        public int ControlWordRegister
        {
            get => Config.Drive.ControlWordRegister;
            set { Config.Drive.ControlWordRegister = value; OnPropertyChanged(); }
        }

        public int SpeedSetRegister
        {
            get => Config.Drive.SpeedSetRegister;
            set { Config.Drive.SpeedSetRegister = value; OnPropertyChanged(); }
        }

        public int TorqueSetRegister
        {
            get => Config.Drive.TorqueSetRegister;
            set { Config.Drive.TorqueSetRegister = value; OnPropertyChanged(); }
        }

        public int FeedbackStartRegister
        {
            get => Config.Drive.FeedbackStartRegister;
            set { Config.Drive.FeedbackStartRegister = value; OnPropertyChanged(); }
        }

        public double SpeedFeedbackScale
        {
            get => Config.Drive.SpeedFeedbackScale;
            set { Config.Drive.SpeedFeedbackScale = value; OnPropertyChanged(); }
        }

        public double TorqueFeedbackScale
        {
            get => Config.Drive.TorqueFeedbackScale;
            set { Config.Drive.TorqueFeedbackScale = value; OnPropertyChanged(); }
        }

        public bool AutoSwitchMode
        {
            get => Config.Drive.AutoSwitchMode;
            set { Config.Drive.AutoSwitchMode = value; OnPropertyChanged(); }
        }

        private string _diagnosticText = "";
        public string DiagnosticText
        {
            get => _diagnosticText;
            private set => SetField(ref _diagnosticText, value);
        }

        // ==================== 命令 ====================
        public ICommand ConnectCommand { get; }
        public ICommand ScanCommand { get; }
        public ICommand EnableCommand { get; }
        public ICommand ForwardCommand { get; }
        public ICommand ReverseCommand { get; }
        public ICommand StopCommand { get; }
        public ICommand ApplyCommand { get; }
        public ICommand SaveConfigCommand { get; }
        public ICommand ResetWorkCommand { get; }
        public ICommand ResetMotorCommand { get; }
        public ICommand ClearLogCommand { get; }
        public ICommand FaultResetCommand { get; }
        public ICommand ReadTestCommand { get; }
        public ICommand ReadBrakeParamsCommand { get; }
        public ICommand WriteBrakeParamsCommand { get; }

        // ==================== 高级：制动电阻参数（H02-24 ~ H02-27） ====================
        private const int BrakeCoolingRegister = 0x0218;      // H02-24 电阻散热系数 %
        private const int BrakeModeRegister = 0x0219;          // H02-25 制动电阻设置
        private const int BrakePowerRegister = 0x021A;         // H02-26 外接制动电阻功率 W
        private const int BrakeResistanceRegister = 0x021B;    // H02-27 外接制动电阻阻值 Ω
        private const int BrakeMinResistanceRegister = 0x0215; // H02-21 允许的最小阻值（只读）

        private int _brakeCoolingPercent = 50;
        private int _brakeSettingMode = 1;
        private int _brakePowerW = 10000;
        private int _brakeResistanceOhm = 50;

        /// <summary>H02-24 电阻散热系数（%）。</summary>
        public int BrakeCoolingPercent
        {
            get => _brakeCoolingPercent;
            set => SetField(ref _brakeCoolingPercent, value);
        }

        /// <summary>H02-25 制动电阻设置：1=外接自然冷却，2=外接强迫风冷，3=不用电阻。</summary>
        public int BrakeSettingMode
        {
            get => _brakeSettingMode;
            set => SetField(ref _brakeSettingMode, value);
        }

        /// <summary>H02-26 外接制动电阻功率（W）。</summary>
        public int BrakePowerW
        {
            get => _brakePowerW;
            set => SetField(ref _brakePowerW, value);
        }

        /// <summary>H02-27 外接制动电阻阻值（Ω），不得小于 H02-21。</summary>
        public int BrakeResistanceOhm
        {
            get => _brakeResistanceOhm;
            set => SetField(ref _brakeResistanceOhm, value);
        }

        /// <summary>
        /// 寄存器映射配置区是否可见（从站号/地址/系数/保存配置）。
        /// 默认隐藏，避免现场误改地址；在主界面连续按 5 次 Ctrl 才显示。
        /// 制动电阻参数区不受此开关影响，始终可见。
        /// </summary>
        private bool _advancedVisible;
        public bool AdvancedVisible
        {
            get => _advancedVisible;
            private set => SetField(ref _advancedVisible, value);
        }

        /// <summary>切换寄存器映射配置区的可见性（连续按 5 次 Ctrl 触发）。</summary>
        public void ToggleAdvancedVisible()
        {
            AdvancedVisible = !AdvancedVisible;
            Log.Information("寄存器配置区{State}", AdvancedVisible ? "已显示（连按 5 次 Ctrl）" : "已隐藏");
            if (AdvancedVisible)
            {
                Status("寄存器配置区已显示：可修改地址映射与保存配置。", WarnBrush);
            }
            else
            {
                Status("寄存器配置区已隐藏。", InfoBrush);
            }
        }

        public OperationViewModel()
        {
            Config = AppConfig.Load();

            _rollerDiameterMm = Config.Roller.DiameterMm;
            _mode = Config.Work.Mode;
            _targetSpeedKmh = Config.Work.TargetSpeedKmh;
            _dragTorqueNm = Config.Work.DragTorqueNm;
            _torqueRampStepNm = Config.Work.TorqueRampStepNm;
            _ratedPowerKw = Config.Motor.RatedPowerKw;
            _motorModel = Config.Motor.Model;
            _ratedSpeedRpm = Config.Motor.RatedSpeedRpm;
            _ratedTorqueNm = Config.Motor.RatedTorqueNm;
            _controlFramesOnly = Config.Ui.ControlFramesOnly;
            _simulation = Config.Ui.Simulation;

            _serial.SlaveId = (byte)Config.Drive.SlaveId;
            _serial.TimeoutMs = Config.Drive.TimeoutMs;
            _serial.Retries = Config.Drive.Retries;
            _serial.Baudrate = Config.Serial.Baudrate;
            _serial.FrameSent += OnFrameSent;
            _serial.FrameReceived += OnFrameReceived;

            ConnectCommand = new AsyncCommand(async _ => await ToggleConnectionAsync());
            ScanCommand = new SyncCommand(_ => ScanPorts());
            EnableCommand = new AsyncCommand(async _ => await ToggleEnableAsync());
            ForwardCommand = new AsyncCommand(async _ => await SetDirectionAsync(1));
            ReverseCommand = new AsyncCommand(async _ => await SetDirectionAsync(2));
            StopCommand = new AsyncCommand(async _ => await StopAsync());
            ApplyCommand = new AsyncCommand(async _ => await ApplySetpointsAsync());
            SaveConfigCommand = new SyncCommand(_ => { SaveConfig(); Status("配置已保存到 " + AppConfig.ConfigPath, OkBrush); });
            ResetWorkCommand = new AsyncCommand(async _ => await ResetWorkDefaultsAsync());
            ResetMotorCommand = new SyncCommand(_ => ResetMotorDefaults());
            ClearLogCommand = new SyncCommand(_ => MessageList.Clear());
            FaultResetCommand = new AsyncCommand(async _ => await FaultResetAsync());
            ReadTestCommand = new AsyncCommand(async _ => await ReadTestAsync());
            ReadBrakeParamsCommand = new AsyncCommand(async _ => await ReadBrakeParamsAsync());
            WriteBrakeParamsCommand = new AsyncCommand(async _ => await WriteBrakeParamsAsync());

            ScanPorts();

            if (!string.IsNullOrWhiteSpace(Config.Serial.PortName) && DevInfos.Contains(Config.Serial.PortName))
            {
                _selectedPort = Config.Serial.PortName;
            }
            else if (DevInfos.Count > 0)
            {
                _selectedPort = DevInfos[0];
            }

            if (_simulation) StartLoops();
        }

        // ==================== 连接 ====================
        private void ScanPorts()
        {
            if (_serial.ScanPort() == 0)
            {
                DevInfos.Clear();
                foreach (var name in _serial.DevInfos.Keys)
                {
                    DevInfos.Add(name);
                }
                if (SelectedPort == null && DevInfos.Count > 0) SelectedPort = DevInfos[0];
                Status($"扫描到 {DevInfos.Count} 个串口。", InfoBrush);
            }
            else
            {
                Status("串口枚举失败。", ErrorBrush);
            }
        }

        private async Task ToggleConnectionAsync()
        {
            if (IsConnected)
            {
                await DisconnectAsync();
                return;
            }

            if (string.IsNullOrWhiteSpace(SelectedPort))
            {
                Status("请先选择串口。", WarnBrush);
                return;
            }

            _serial.PortName = SelectedPort;
            _serial.Baudrate = Config.Serial.Baudrate;
            _serial.DataBits = Config.Serial.DataBits;
            _serial.StopBits = (byte)Config.Serial.StopBits;
            _serial.SlaveId = (byte)Config.Drive.SlaveId;

            if (_serial.Open() == 0)
            {
                IsConnected = true;
                _commOk = 0;
                _commFail = 0;
                Log.Information("串口已打开：{Port} {Baud} {Data}{Parity}{Stop}，从站 {Slave}",
                    SelectedPort, Config.Serial.Baudrate, Config.Serial.DataBits,
                    "N", Config.Serial.StopBits, Config.Drive.SlaveId);
                Status("串口已连接，正在读取驱动器数据…", OkBrush);
                StartLoops();

                var regs = await _serial.ReadHoldingRegistersAsync(
                    (ushort)Config.Drive.FeedbackStartRegister,
                    (ushort)Math.Max(3, Config.Drive.FeedbackRegisterCount));
                if (regs == null)
                {
                    Status($"串口已连接，但读反馈寄存器失败：{_serial.LastError}", WarnBrush);
                }
                else
                {
                    Status("通讯正常，实时数据已刷新。", OkBrush);
                }
            }
            else
            {
                IsConnected = false;
                Log.Warning("串口打开失败：{Port} {Error}", SelectedPort, _serial.LastError);
                Status($"串口打开失败：{_serial.LastError}", ErrorBrush);
            }
        }

        private async Task DisconnectAsync()
        {
            try
            {
                if (IsEnabled)
                {
                    IsEnabled = false;
                    await WriteControlWordAsync(CancellationToken.None);
                }
            }
            catch { }

            StopLoops();
            _serial.Stop();
            IsConnected = false;
            Log.Information("已断开串口");
            Status("已断开连接。", InfoBrush);
        }

        // ==================== 运行循环 ====================
        private void StartLoops()
        {
            StopLoops();
            _loopCts = new CancellationTokenSource();
            var ct = _loopCts.Token;
            _pollTask = Task.Run(() => PollLoopAsync(ct));
            _controlTask = Task.Run(() => ControlLoopAsync(ct));
        }

        private void StopLoops()
        {
            try
            {
                _loopCts?.Cancel();
            }
            catch { }
            _loopCts?.Dispose();
            _loopCts = null;
            _pollTask = null;
            _controlTask = null;
        }

        private async Task PollLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    if (Simulation) SimulateStep();
                    else if (IsConnected) await PollOnceAsync(ct);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { Log.Error(ex, "轮询循环异常"); }

                try { await Task.Delay(Math.Max(50, Config.Drive.PollIntervalMs), ct); }
                catch (OperationCanceledException) { break; }
            }
        }

        private async Task ControlLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    if (!Simulation && IsConnected && IsEnabled && !_tripped)
                    {
                        _tick++;

                        if (Mode == RunMode.Dragging)
                        {
                            // 100 ms 粒度推进阶梯，保证 500 ms 步进节奏准确；
                            // 通讯仍按 300 ms 一次下发，避免把串口压太满。
                            StepTorqueRamp(true);
                            if (_tick % 3 == 0)
                            {
                                await WriteTorqueCommandAsync(ct);
                                await WriteControlWordAsync(ct);
                            }
                        }
                        else if (_tick % 3 == 0 && !_switchingDirection)
                        {
                            StepTorqueRamp(false);
                            await WriteSpeedCommandAsync(ct);
                            await WriteControlWordAsync(ct);
                        }
                    }
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { Log.Error(ex, "控制循环异常"); }

                try { await Task.Delay(100, ct); }
                catch (OperationCanceledException) { break; }
            }
        }

        private async Task PollOnceAsync(CancellationToken ct)
        {
            var drive = Config.Drive;
            ushort count = (ushort)Math.Max(3, drive.FeedbackRegisterCount);

            _pollingTransaction = true;
            ushort[]? regs;
            try
            {
                regs = await _serial.ReadHoldingRegistersAsync((ushort)drive.FeedbackStartRegister, count, ct);
            }
            finally
            {
                _pollingTransaction = false;
            }

            if (regs == null)
            {
                _commFail++;
                UpdateCommQuality();
                return;
            }

            _commOk++;
            UpdateCommQuality();

            double rpm = ReadSigned(regs, drive.SpeedFeedbackIndex, drive.SpeedFeedbackIs32Bit, drive.LowWordFirst)
                         * drive.SpeedFeedbackScale;
            double torquePercent = ReadSigned(regs, drive.TorqueFeedbackIndex, drive.TorqueFeedbackIs32Bit, drive.LowWordFirst)
                                   * drive.TorqueFeedbackScale;

            ApplyReadings(rpm, torquePercent);

            // 母线电压：每 N 次轮询读一次，单独一次读，失败不计入通讯成功率。
            int every = Math.Max(1, Config.Safety.BusVoltagePollEvery);
            if (++_busPollCounter >= every)
            {
                _busPollCounter = 0;
                var bus = await _serial.ReadHoldingRegistersAsync((ushort)Config.Safety.BusVoltageRegister, 1, ct);
                if (bus != null && bus.Length > 0)
                {
                    _busVoltageVolts = bus[0] * Config.Safety.BusVoltageScale;
                    OnPropertyChanged(nameof(BusVoltageText));
                    CheckBusVoltage();
                }
            }

            await PollMonitorAsync(ct);
        }

        /// <summary>
        /// 电机实时监测：每次轮询只额外读 1 个寄存器，5 个槽位轮转（约 1 s 刷新一遍），
        /// 不额外占满 57600 串口。失败不计入通讯成功率。
        /// </summary>
        private async Task PollMonitorAsync(CancellationToken ct)
        {
            // 速度指令 H0B-01 本来就在反馈块里（start+1），直接取，不额外读。
            var regs = await _serial.ReadHoldingRegistersAsync(
                (ushort)Config.Drive.FeedbackStartRegister, 3, ct);
            if (regs is { Length: >= 3 })
            {
                int speedCmd = unchecked((short)regs[1]);
                SetMonitor(() =>
                {
                    if (_monSpeedCmdRpm == speedCmd) return;
                    _monSpeedCmdRpm = speedCmd;
                    OnPropertyChanged(nameof(MonitorSpeedCmdText));
                });
            }

            _monTick++;
            switch (_monTick % 5)
            {
                case 0:
                {
                    var r = await _serial.ReadHoldingRegistersAsync(0x0B18, 1, ct); // H0B-24 相电流 0.1 A
                    if (r is { Length: > 0 })
                    {
                        double a = r[0] / 10.0;
                        SetMonitor(() =>
                        {
                            _monCurrentA = a;
                            OnPropertyChanged(nameof(MonitorCurrentText));
                        });
                    }
                    break;
                }
                case 1:
                {
                    var r = await _serial.ReadHoldingRegistersAsync(0x0B1B, 1, ct); // H0B-27 模块温度 ℃
                    if (r is { Length: > 0 })
                    {
                        int t = unchecked((short)r[0]);
                        SetMonitor(() =>
                        {
                            _monTempC = t;
                            OnPropertyChanged(nameof(MonitorTempText));
                        });
                    }
                    break;
                }
                case 2:
                {
                    var r = await _serial.ReadHoldingRegistersAsync(0x0B0C, 1, ct); // H0B-12 平均负载率 %
                    if (r is { Length: > 0 })
                    {
                        int p = unchecked((short)r[0]);
                        SetMonitor(() =>
                        {
                            _monLoadPercent = p;
                            OnPropertyChanged(nameof(MonitorLoadText));
                        });
                    }
                    break;
                }
                case 3:
                {
                    var r = await _serial.ReadHoldingRegistersAsync(0x0B03, 1, ct); // H0B-03 DI 状态
                    if (r is { Length: > 0 })
                    {
                        int v = r[0];
                        SetMonitor(() =>
                        {
                            _monDi = v;
                            OnPropertyChanged(nameof(MonitorDiText));
                        });
                    }
                    break;
                }
                default:
                {
                    var r = await _serial.ReadHoldingRegistersAsync(0x0B05, 1, ct); // H0B-05 DO 状态
                    if (r is { Length: > 0 })
                    {
                        int v = r[0];
                        SetMonitor(() =>
                        {
                            _monDo = v;
                            OnPropertyChanged(nameof(MonitorDoText));
                        });
                    }

                    var f = await _serial.ReadHoldingRegistersAsync(
                        (ushort)Config.Drive.FaultCodeRegister, 1, ct); // H0B-34 故障码
                    if (f is { Length: > 0 })
                    {
                        int code = f[0];
                        SetMonitor(() =>
                        {
                            _monFaultCode = code;
                            OnPropertyChanged(nameof(MonitorFaultText));
                        });
                    }
                    break;
                }
            }
        }

        /// <summary>
        /// 母线过压保护：被拖行（回馈）工况下，电机把能量倒灌回母线，电压顶到 760 V 就报 Er.400。
        /// 这里在 700 V 先把转矩给定压到 0，等电压回落再恢复，让现场先能跑而不是直接跳闸。
        /// </summary>
        private void CheckBusVoltage()
        {
            double limit = Config.Safety.BusOverVoltageVolt;
            bool over = _busVoltageVolts >= limit;

            if (over && !_busOverVoltage)
            {
                _busOverVoltage = true;
                Log.Warning("母线过压保护动作：{V:F0} V ≥ 阈值 {L:F0} V，转矩给定压到 0（检查制动电阻与回馈能量）",
                    _busVoltageVolts, limit);
                Status($"母线过压：{_busVoltageVolts:F0} V，已把转矩给定压到 0（制动电阻不足，见 Er.400）", WarnBrush);
            }
            else if (!over && _busOverVoltage && _busVoltageVolts < limit - 20)
            {
                _busOverVoltage = false;
                Log.Information("母线电压回落至 {V:F0} V，恢复转矩出力", _busVoltageVolts);
                Status($"母线电压回落至 {_busVoltageVolts:F0} V，恢复出力。", InfoBrush);
            }
        }

        /// <summary>从寄存器块中取出有符号量（16 位或 32 位）。</summary>
        private static double ReadSigned(ushort[] regs, int index, bool is32Bit, bool lowWordFirst)
        {
            if (regs == null || index < 0 || index >= regs.Length) return 0;

            if (!is32Bit)
            {
                return unchecked((short)regs[index]);
            }

            int next = index + 1;
            if (next >= regs.Length) return unchecked((short)regs[index]);

            int raw = lowWordFirst
                ? (regs[index] | (regs[next] << 16))
                : ((regs[index] << 16) | regs[next]);

            return raw;
        }

        private void UpdateCommQuality()
        {
            long total = _commOk + _commFail;
            if (total <= 0) return;
            double rate = _commOk * 100.0 / total;
            RunOnUi(() => CommQuality = $"{rate:F1}%  ({_commOk}/{total})");
        }

        private void ApplyReadings(double rpm, double torquePercent)
        {
            RunOnUi(() =>
            {
                ActualSpeedRpm = rpm;
                ActualSpeedKmh = RollerMath.RpmToKmh(rpm, RollerDiameterMm);
                ActualTorquePercent = torquePercent;
                ActualTorqueNm = RollerMath.PercentToNm(torquePercent, EffectiveRatedTorqueNm);
                ActualPowerKw = RollerMath.PowerKw(ActualTorqueNm, rpm);

                UpdateTrend();
                CheckSafety(rpm);
            });
        }

        private double _surgeRefRpm;
        private long _surgeRefTick;

        private void CheckSafety(double rpm)
        {
            if (!IsEnabled || Mode != RunMode.Dragging)
            {
                _surgeRefTick = 0;
                return;
            }

            // 1) 转速突变：被拖行时外部负载突然脱开，滚筒会带着电机直线飞转。
            //    用固定观察窗口比较 |rpm| 的上涨量，超过设定速率即在 1 秒内切断转矩输出。
            long now = Environment.TickCount64;
            int windowMs = Math.Max(100, Config.Safety.SpeedSurgeWindowMs);
            if (_surgeRefTick == 0)
            {
                _surgeRefRpm = rpm;
                _surgeRefTick = now;
            }
            else if (now - _surgeRefTick >= windowMs)
            {
                double dtSec = (now - _surgeRefTick) / 1000.0;
                double rise = Math.Abs(rpm) - Math.Abs(_surgeRefRpm);
                double rate = rise / dtSec;

                if (rate > Config.Safety.SpeedSurgeRpmPerSec)
                {
                    Trip($"转速突变保护：{Math.Abs(_surgeRefRpm):F0} → {Math.Abs(rpm):F0} rpm（{rate:F0} rpm/s，阈值 {Config.Safety.SpeedSurgeRpmPerSec:F0}），已切断转矩输出");
                    return;
                }

                _surgeRefRpm = rpm;
                _surgeRefTick = now;
            }

            // 2) 紧急速度上限：突变检测失灵时的兜底
            double emergency = Config.Safety.EmergencySpeedKmh;
            if (Math.Abs(ActualSpeedKmh) >= emergency)
            {
                Trip($"紧急速度保护：{ActualSpeedKmh:F1} km/h 达到上限 {emergency:F0} km/h，已切断转矩输出");
                return;
            }

            // 3) 常规超速
            double limit = Config.Safety.MaxSpeedKmh;
            if (Math.Abs(ActualSpeedKmh) > limit)
            {
                Trip($"超速保护动作：实测 {ActualSpeedKmh:F1} km/h 超过 {limit:F0} km/h，已撤销使能");
            }
        }

        /// <summary>安全联锁跳闸：切转矩、撤使能、锁存提示。</summary>
        private void Trip(string message)
        {
            IsOverSpeed = true;
            _tripped = true;
            IsEnabled = false;
            _surgeRefTick = 0;

            Log.Warning("{Message}", message);
            Status(message, ErrorBrush);
            _ = EmergencyStopAsync();
        }

        private async Task EmergencyStopAsync()
        {
            try
            {
                await WriteTorqueCommandAsync(CancellationToken.None, forceZero: true);
                await WriteControlWordAsync(CancellationToken.None);
                await WriteSpeedSetAsync(0, CancellationToken.None);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "紧急停止指令下发失败");
            }
        }

        // ==================== 控制 ====================
        private async Task ToggleEnableAsync()
        {
            if (!CanOperate)
            {
                Status("请先连接串口，或打开模拟数据。", WarnBrush);
                return;
            }

            if (IsEnabled)
            {
                IsEnabled = false;
                await WriteControlWordAsync(CancellationToken.None);
                await WriteTorqueCommandAsync(CancellationToken.None, forceZero: true);
                await WriteSpeedSetAsync(0, CancellationToken.None);
                Log.Information("撤销使能，输出归零");
                Status("已撤销使能。", InfoBrush);
                return;
            }

            _tripped = false;
            IsOverSpeed = false;
            _busOverVoltage = false;
            _surgeRefTick = 0;

            if (Mode == RunMode.Dragging)
            {
                await EnterTorqueModeAsync(CancellationToken.None);
                await WriteTorqueCommandAsync(CancellationToken.None, forceZero: true);
            }
            else
            {
                await EnterSpeedModeAsync(CancellationToken.None);

                // 使能后必须静止：方向位清零、速度给定先写 0，
                // 只有操作员点「正转 / 反转」才下发目标转速开始转动。
                _direction = 0;
                OnPropertyChanged(nameof(DirectionText));
                await WriteSpeedSetAsync(0, CancellationToken.None);
            }

            IsEnabled = true;

            if (Mode == RunMode.Towing)
            {
                Log.Information("使能：拖行模式，目标 {Kmh:F1} km/h（{Rpm:F0} rpm），模拟={Sim}",
                    TargetSpeedKmh, TargetSpeedRpm, Simulation);
            }
            else
            {
                Log.Information("使能：被拖行模式，阻力矩 {Nm:F1} N·m（{Pct:F0}%），阶梯 {Step:F2} N·m / {Interval} ms，模拟={Sim}",
                    DragTorqueNm, DragTorquePercent, TorqueRampStepNm, TorqueRampIntervalMs, Simulation);
            }

            bool vdiMode = string.Equals(Config.Drive.EnableMode, "VDI", StringComparison.OrdinalIgnoreCase);

            if (!Simulation)
            {
                bool ok = await WriteControlWordAsync(CancellationToken.None);
                if (!ok)
                {
                    IsEnabled = false;
                    Status($"使能指令下发失败：{_serial.LastError}", ErrorBrush);
                    return;
                }

                // 通讯成功 ≠ 电机通电。读回 H0b.01/H0b.02 与 H0C.09，确认驱动器真的励磁。
                string? warn = await VerifyServoEnergizedAsync(vdiMode);
                if (warn != null)
                {
                    Status(warn, WarnBrush);
                    return;
                }
            }

            string tail = vdiMode ? "。" : "；使能由现场 DI 开关控制（S-ON 需闭合）。";

            Status(Mode == RunMode.Towing
                ? $"使能成功：已励磁待命，点「正转 / 反转」开始转动（目标 {TargetSpeedKmh:F1} km/h = {TargetSpeedRpm:F0} rpm）{tail}"
                : $"使能成功：被拖行模式，阻力矩 {DragTorqueNm:F1} N·m{tail}", OkBrush);
        }

        /// <summary>
        /// 切换转向。电机仍在转动时先减速到接近 0 rpm，确认停转后再换向，避免带速反接。
        /// </summary>
        private async Task SetDirectionAsync(int direction)
        {
            if (!CanOperate)
            {
                Status("请先连接串口，或打开模拟数据。", WarnBrush);
                return;
            }
            if (Mode == RunMode.Dragging)
            {
                Status("被拖行模式下不控制转向，转速由车轮决定。", WarnBrush);
                return;
            }
            if (_switchingDirection)
            {
                Status("正在换向减速，请稍候…", WarnBrush);
                return;
            }
            if (IsEnabled && _direction == direction)
            {
                Status(direction == 1 ? "当前已是正转运行。" : "当前已是反转运行。", InfoBrush);
                return;
            }

            bool running = IsEnabled && (Simulation || IsConnected);
            double speed = Math.Abs(ActualSpeedRpm);
            double stopThreshold = Config.Safety.DirectionSwitchSpeedRpm;

            // 未运行或已停转：直接换向
            if (!running || speed <= stopThreshold)
            {
                await ApplyDirectionAsync(direction, running);
                return;
            }

            _switchingDirection = true;
            try
            {
                Status($"换向准备：{speed:F0} rpm → 0，减速中…", WarnBrush);
                _speedOverrideActive = true;

                if (!Simulation)
                {
                    await WriteSpeedSetAsync(0, CancellationToken.None);
                    await WriteControlWordAsync(CancellationToken.None);
                }

                int timeout = Config.Safety.DirectionSwitchTimeoutMs;
                var started = DateTime.UtcNow;
                int ticks = 0;
                while (Math.Abs(ActualSpeedRpm) > stopThreshold)
                {
                    if ((DateTime.UtcNow - started).TotalMilliseconds > timeout)
                    {
                        _speedOverrideActive = false;
                        if (!Simulation)
                        {
                            await WriteSpeedSetAsync(TargetSpeedRpm, CancellationToken.None);
                        }
                        Status($"减速超时（当前 {ActualSpeedRpm:F0} rpm），已放弃换向，仍保持原方向。", ErrorBrush);
                        return;
                    }

                    if (++ticks % 8 == 0)
                    {
                        Status($"换向准备：减速中 {ActualSpeedRpm:F0} rpm → 0…", WarnBrush);
                    }

                    await Task.Delay(120);
                }

                _speedOverrideActive = false;
                Status($"转速已归零（{ActualSpeedRpm:F0} rpm），切换{(direction == 1 ? "正转" : "反转")}…", InfoBrush);
                await ApplyDirectionAsync(direction, true);
            }
            finally
            {
                _switchingDirection = false;
                _speedOverrideActive = false;
            }
        }

        /// <summary>写入方向位、方向寄存器并（可选）恢复速度给定。</summary>
        private async Task ApplyDirectionAsync(int direction, bool resendSpeed)
        {
            _direction = direction;
            OnPropertyChanged(nameof(DirectionText));

            if (!Simulation)
            {
                if (resendSpeed) await WriteSpeedSetAsync(TargetSpeedRpm, CancellationToken.None);
                await WriteControlWordAsync(CancellationToken.None);
                if (Config.Drive.LegacyDirectionRegister > 0)
                {
                    ushort value = (ushort)(direction == 2
                        ? Config.Drive.ReverseDirectionValue
                        : Config.Drive.ForwardDirectionValue);
                    await WriteRegisterAsync(Config.Drive.LegacyDirectionRegister, value, CancellationToken.None);
                }
            }

            Status(resendSpeed
                ? (direction == 1
                    ? $"正转运行：{TargetSpeedKmh:F1} km/h（{TargetSpeedRpm:F0} rpm）。"
                    : $"反转运行：{TargetSpeedKmh:F1} km/h（{TargetSpeedRpm:F0} rpm）。")
                : $"已选定{(direction == 1 ? "正转" : "反转")}方向，请先点「使能」后才会转动。", OkBrush);
        }

        private async Task StopAsync()
        {
            _direction = 0;
            IsEnabled = false;
            IsOverSpeed = false;
            _speedOverrideActive = false;
            _switchingDirection = false;
            OnPropertyChanged(nameof(DirectionText));

            if (!Simulation && IsConnected)
            {
                await WriteSpeedSetAsync(0, CancellationToken.None);
                await WriteTorqueCommandAsync(CancellationToken.None, forceZero: true);
                await WriteControlWordAsync(CancellationToken.None);
                if (Config.Drive.LegacyDirectionRegister > 0)
                {
                    await WriteRegisterAsync(Config.Drive.LegacyDirectionRegister,
                        (ushort)Config.Drive.ForwardDirectionValue, CancellationToken.None);
                }
            }

            Log.Information("停止：清空速度/转矩给定并撤销使能（模拟={Sim}，连接={Connected}）", Simulation, IsConnected);
            Status("已停止。", InfoBrush);
        }

        /// <summary>运行中切换模式时，重新写控制模式与设定值。</summary>
        private async Task ReapplyModeAsync()
        {
            try
            {
                if (Mode == RunMode.Dragging)
                {
                    await EnterTorqueModeAsync(CancellationToken.None);
                    await WriteTorqueCommandAsync(CancellationToken.None, forceZero: true);
                }
                else
                {
                    await EnterSpeedModeAsync(CancellationToken.None);
                    _direction = 0;
                    OnPropertyChanged(nameof(DirectionText));
                    await WriteSpeedSetAsync(0, CancellationToken.None);
                }

                await WriteControlWordAsync(CancellationToken.None);
                Log.Information("切换运行模式：{Mode}", Mode);
                Status(Mode == RunMode.Dragging
                    ? "已切换到被拖行模式（转矩控制）。"
                    : "已切换到拖行模式（速度控制）。", OkBrush);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "切换运行模式失败");
            }
        }

        private async Task ApplySetpointsAsync()
        {
            if (!Simulation && !IsConnected)
            {
                Status("未连接设备，设定值已保存但未下发。", WarnBrush);
                SaveConfig();
                return;
            }

            if (Mode == RunMode.Towing)
            {
                if (!Simulation && IsEnabled && _direction != 0) await WriteSpeedSetAsync(TargetSpeedRpm, CancellationToken.None);
                Log.Information("应用设定：拖行 {Kmh:F1} km/h = {Rpm:F0} rpm，滚筒 Ø{D:F0} mm，使能={Enabled}",
                    TargetSpeedKmh, TargetSpeedRpm, RollerDiameterMm, IsEnabled);
                Status($"已应用：{TargetSpeedKmh:F1} km/h = {TargetSpeedRpm:F0} rpm（滚筒 Ø{RollerDiameterMm:F0} mm）。", OkBrush);
            }
            else
            {
                if (!Simulation && IsEnabled) await WriteTorqueCommandAsync(CancellationToken.None);

                bool overRated = Math.Abs(DragTorquePercent) > 100.0;
                string rampNote = TorqueRampStepNm <= 0.001
                    ? "直接阶跃"
                    : $"按 {TorqueRampStepNm:F2} N·m / {TorqueRampIntervalMs} ms 阶梯逼近";

                Log.Information("应用设定：被拖行 {Nm:F1} N·m（{Pct:F1}%，超额定={Over}），阶梯 {Step:F2} N·m / {Interval} ms，使能={Enabled}",
                    DragTorqueNm, DragTorquePercent, overRated, TorqueRampStepNm, TorqueRampIntervalMs, IsEnabled);

                Status(overRated
                    ? $"目标阻力矩 {DragTorqueNm:F1} N·m（{DragTorquePercent:F0}%，已超额定），{rampNote}。"
                    : $"目标阻力矩 {DragTorqueNm:F1} N·m = {DragTorquePercent:F1}%，{rampNote}。",
                    overRated ? WarnBrush : OkBrush);
            }

            SaveConfig();
        }

        private async Task FaultResetAsync()
        {
            if (Simulation) { Status("模拟模式：故障已复位。", OkBrush); return; }
            if (!IsConnected) { Status("未连接设备。", WarnBrush); return; }

            // 驱动器要求故障复位前先关断伺服使能，否则写 H0D.01 不生效（面板 Er 码会一直挂着）。
            // 这里无条件先写 0：程序内部 IsEnabled 可能已是 false（上次使能失败自动回退），
            // 但驱动器侧的 VDI 使能位仍为 1，此时复位会被拒绝。
            IsEnabled = false;
            await WriteControlWordAsync(CancellationToken.None);
            await WriteTorqueCommandAsync(CancellationToken.None, forceZero: true);
            await WriteSpeedSetAsync(0, CancellationToken.None);
            Log.Information("清除故障：已撤销使能并清零给定，等待 400 ms 后复位");
            await Task.Delay(400);

            bool ok = await WriteRegisterAsync(Config.Drive.FaultResetRegister, 1, CancellationToken.None);
            if (!ok)
            {
                Status($"故障复位失败：{_serial.LastError}", ErrorBrush);
                return;
            }

            await Task.Delay(300);
            var code = await _serial.ReadHoldingRegistersAsync((ushort)Config.Drive.FaultCodeRegister, 1);
            if (code != null && code.Length > 0 && code[0] != 0)
            {
                Log.Warning("清除故障后 H0b.34 仍为 0x{Code:X4}（{CodeDec}）", code[0], code[0]);
                Status($"已下发复位，但 H0b.34 仍为 {code[0]}（0x{code[0]:X4}），故障未清除：请给驱动器断电重启后再试。", ErrorBrush);
                return;
            }

            Status("已下发故障复位，H0b.34=0，故障已清除。", OkBrush);
        }

        private async Task ReadTestAsync()
        {
            if (!IsConnected) { DiagnosticText = "未连接设备。"; return; }

            var regs = await _serial.ReadHoldingRegistersAsync(
                (ushort)Config.Drive.FeedbackStartRegister,
                (ushort)Math.Max(3, Config.Drive.FeedbackRegisterCount));

            if (regs == null)
            {
                DiagnosticText = $"读取失败：{_serial.LastError}";
                return;
            }

            DiagnosticText = $"0x{Config.Drive.FeedbackStartRegister:X4} 起 {regs.Length} 个字：" +
                             string.Join(" ", regs.Select(r => $"0x{r:X4}({(short)r})"));
        }

        // ==================== 高级：制动电阻参数读写 ====================
        /// <summary>读 H02-24 ~ H02-27 四个功能码，填入高级设置输入框。</summary>
        private async Task ReadBrakeParamsAsync()
        {
            if (!IsConnected) { Status("未连接设备，无法读取制动电阻参数。", WarnBrush); return; }

            var regs = await _serial.ReadHoldingRegistersAsync(BrakeCoolingRegister, 4);
            if (regs == null || regs.Length < 4)
            {
                Status($"读取制动电阻参数失败：{_serial.LastError}", ErrorBrush);
                Log.Warning("读取 H02-24~27 失败：{Err}", _serial.LastError);
                return;
            }

            BrakeCoolingPercent = regs[0];
            BrakeSettingMode = regs[1];
            BrakePowerW = regs[2];
            BrakeResistanceOhm = regs[3];

            Log.Information("读取制动电阻参数：H02-24={A}%、H02-25={B}、H02-26={C} W、H02-27={D} Ω",
                regs[0], regs[1], regs[2], regs[3]);
            Status($"已读取：散热系数 {regs[0]}%、设置 {regs[1]}、功率 {regs[2]} W、阻值 {regs[3]} Ω", OkBrush);
        }

        /// <summary>
        /// 写 H02-24 ~ H02-27。三项硬校验：
        /// 1) 必须已连接；2) 必须未使能（H02 组为停机设定）；3) 阻值不得小于 H02-21，否则必报 Er.922 且制动管关闭。
        /// </summary>
        private async Task WriteBrakeParamsAsync()
        {
            if (!IsConnected) { Status("未连接设备，无法写入。", WarnBrush); return; }
            if (IsEnabled) { Status("请先撤销使能，再修改制动电阻参数（H02 组为停机设定）。", WarnBrush); return; }

            var minRegs = await _serial.ReadHoldingRegistersAsync(BrakeMinResistanceRegister, 1);
            int minOhm = minRegs != null && minRegs.Length > 0 ? minRegs[0] : 0;

            if (minOhm > 0 && BrakeResistanceOhm < minOhm)
            {
                string msg = $"阻值 {BrakeResistanceOhm} Ω 小于驱动器允许最小值 {minOhm} Ω（H02-21），"
                             + "写入会立刻触发 Er.922 并关闭制动管，已拒绝。";
                Log.Warning("拒绝写入制动电阻参数：{Msg}", msg);
                Status(msg, ErrorBrush);
                return;
            }

            var items = new (int Addr, int Value, string Name)[]
            {
                (BrakeCoolingRegister, BrakeCoolingPercent, "H02-24 散热系数"),
                (BrakeModeRegister, BrakeSettingMode, "H02-25 制动电阻设置"),
                (BrakePowerRegister, BrakePowerW, "H02-26 电阻功率"),
                (BrakeResistanceRegister, BrakeResistanceOhm, "H02-27 电阻阻值"),
            };

            foreach (var it in items)
            {
                if (it.Value < 0 || it.Value > 65535)
                {
                    Status($"{it.Name} 的值 {it.Value} 超出 0~65535。", ErrorBrush);
                    return;
                }
                if (!await WriteRegisterAsync(it.Addr, (ushort)it.Value, CancellationToken.None))
                {
                    Status($"写入 {it.Name} 失败：{_serial.LastError}", ErrorBrush);
                    Log.Warning("写入 {Name}(0x{Addr:X4})={Value} 失败：{Err}", it.Name, it.Addr, it.Value, _serial.LastError);
                    return;
                }
            }

            Log.Information("写入制动电阻参数：H02-24={A}%、H02-25={B}、H02-26={C} W、H02-27={D} Ω",
                BrakeCoolingPercent, BrakeSettingMode, BrakePowerW, BrakeResistanceOhm);

            await Task.Delay(300);
            await ReadBrakeParamsAsync();
            Status($"已写入并回读确认：散热系数 {BrakeCoolingPercent}%、设置 {BrakeSettingMode}、"
                   + $"功率 {BrakePowerW} W、阻值 {BrakeResistanceOhm} Ω", OkBrush);
        }

        // ==================== 寄存器写入 ====================
        /// <summary>
        /// 使能自检：通讯成功不代表电机通电。读 H0C.09 与 H0b.01/H0b.02，
        /// 判断驱动器是否真的励磁。返回 null 表示正常，否则返回给用户看的告警文本。
        /// </summary>
        private async Task<string?> VerifyServoEnergizedAsync(bool vdiMode)
        {
            try
            {
                // 故障锁存时驱动器拒绝励磁，H0b.01/H0b.02 会一直是 0。
                // 若这里不先查 H0b.34，就会把现场引到 S-ON / H0C.09 上，白折腾一圈。
                var fault = await _serial.ReadHoldingRegistersAsync((ushort)Config.Drive.FaultCodeRegister, 1);
                if (fault != null && fault.Length > 0 && fault[0] != 0)
                {
                    Log.Warning("使能自检：驱动器有故障 H0b.34=0x{Code:X4}（{CodeDec}）", fault[0], fault[0]);
                    return $"驱动器存在故障 H0b.34={fault[0]}（0x{fault[0]:X4}），面板上会显示对应的 Er 码；"
                           + "请先点『清除故障』（复位会自动先撤销使能），清掉后再使能。";
                }

                if (vdiMode)
                {
                    var vdi = await _serial.ReadHoldingRegistersAsync((ushort)Config.Drive.VdiEnableParamRegister, 1);
                    if (vdi != null && vdi.Length > 0 && vdi[0] == 0)
                    {
                        Log.Warning("使能自检：H0C.09=0，通信 VDI 未使能");
                        return "使能位已写 H31.00，但驱动器 H0C.09=0（通信VDI未使能），VDI 不会生效："
                               + "请把 H0C.09 置 1（H17.00=1 定义 VDI1=伺服使能）后给驱动器断电重启。";
                    }
                }

                await Task.Delay(400);

                var regs = await _serial.ReadHoldingRegistersAsync((ushort)Config.Drive.FeedbackStartRegister, 3);
                if (regs == null || regs.Length < 3) return null;

                int speedCmd = unchecked((short)regs[1]);
                double torqueCmd = unchecked((short)regs[2]) * 0.1;
                Log.Information("使能自检：H0b.01 速度指令 {Speed} rpm，H0b.02 内部转矩指令 {Torque:F1}%",
                    speedCmd, torqueCmd);

                const string vdiHint = "（H0C.09 属“停机更改”，改完需给驱动器断电重启才生效；也可改用现场 S-ON 硬线使能）";
                const string diHint = "，请确认现场 S-ON 已闭合、主回路已上电";

                if (Mode == RunMode.Dragging && Math.Abs(DragTorquePercent) > 0.05 && Math.Abs(torqueCmd) < 0.05)
                {
                    return "驱动器未励磁：H0b.02 内部转矩指令仍为 0，电机没有加力" + (vdiMode ? vdiHint : diHint) + "。";
                }

                if (Mode == RunMode.Towing && Math.Abs(TargetSpeedRpm) > 1 && Math.Abs(speedCmd) < 1)
                {
                    return "驱动器未励磁：H0b.01 速度指令仍为 0，电机不会转" + (vdiMode ? vdiHint : diHint) + "。";
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "使能自检读取状态失败");
            }

            return null;
        }

        private async Task<bool> WriteControlWordAsync(CancellationToken ct)
        {
            // 物理 DI 使能：驱动器 S-ON 由现场开关给定，程序不参与启停，这里视为成功。
            if (!string.Equals(Config.Drive.EnableMode, "VDI", StringComparison.OrdinalIgnoreCase))
                return true;

            // 通讯 VDI 使能：只置 H31.00 里“伺服使能”对应的那一位，其余位保持 0。
            int value = 0;
            if (IsEnabled && !_tripped) value |= Config.Drive.VdiEnableBit;

            return await WriteRegisterAsync(Config.Drive.ControlWordRegister, (ushort)value, ct);
        }

        private async Task<bool> WriteSpeedSetAsync(double rpm, CancellationToken ct)
        {
            return await WriteScaledAsync(Config.Drive.SpeedSetRegister, rpm,
                Config.Drive.SpeedSetIs32Bit, Config.Drive.SpeedSetUnitRpm, ct);
        }

        private Task<bool> WriteSpeedCommandAsync(CancellationToken ct)
        {
            double rpm = _speedOverrideActive ? 0 : TargetSpeedRpm;
            // SV630P 的正反转由速度给定的正负号决定，没有独立的方向寄存器。
            if (_direction == 2) rpm = -Math.Abs(rpm);
            else if (_direction == 1) rpm = Math.Abs(rpm);
            else rpm = 0;  // 未选转向：保持 0，等操作员点正转/反转
            return WriteSpeedSetAsync(rpm, ct);
        }

        /// <summary>
        /// 解析阻力矩方向：默认与滚筒转向相反；一旦锁定，只有实测转速持续超过
        /// DragDirectionHoldMs 且绝对值大于 DragDirectionMinRpm 才允许翻转。
        /// 这样滚筒在 0 附近抖动时给定符号不会来回跳，避免转矩自激振荡。
        /// </summary>
        private int ResolveTorqueSign()
        {
            int signDefault = Config.Safety.DragTorqueSign >= 0 ? 1 : -1;
            if (_torqueSignLocked == 0) _torqueSignLocked = signDefault;

            double rpm = ActualSpeedRpm;
            double minRpm = Math.Max(1.0, Config.Safety.DragDirectionMinRpm);

            if (Math.Abs(rpm) < minRpm)
            {
                // 转速落在死区：撤销待确认的翻转，保持锁定方向
                _torqueSignPendingTick = 0;
                return _torqueSignLocked;
            }

            int desired = Math.Sign(rpm) * signDefault;
            if (desired == _torqueSignLocked)
            {
                _torqueSignPendingTick = 0;
                return _torqueSignLocked;
            }

            long now = Environment.TickCount64;
            if (_torqueSignPendingTick == 0)
            {
                _torqueSignPendingTick = now;
                return _torqueSignLocked;
            }

            if (now - _torqueSignPendingTick >= Config.Safety.DragDirectionHoldMs)
            {
                _torqueSignLocked = desired;
                _torqueSignPendingTick = 0;
                Log.Information("阻力矩方向锁定切换：滚筒 {Dir} {Rpm:F0} rpm，阻力矩符号 {Sign}",
                    rpm >= 0 ? "正转" : "反转", rpm, desired);
            }

            return _torqueSignLocked;
        }

        /// <summary>
        /// 阻力矩阶梯：每个周期把实际下发值朝目标转矩挪一个步长。
        /// 目标方向随滚筒实际转向自动取反；enabled=false 时归零，下次使能从 0 开始爬坡。
        /// </summary>
        private void StepTorqueRamp(bool enabled)
        {
            bool changed = false;

            lock (_torqueRampLock)
            {
                if (!enabled)
                {
                    if (Math.Abs(_torqueCmdPercent) > 0.0001)
                    {
                        _torqueCmdPercent = 0;
                        changed = true;
                    }
                    _lastTorqueStepTick = 0;
                }
                else if (_busOverVoltage)
                {
                    // 母线过压：转矩给定立即回 0，等 CheckBusVoltage 判定回落后再重新爬坡
                    if (Math.Abs(_torqueCmdPercent) > 0.0001)
                    {
                        _torqueCmdPercent = 0;
                        changed = true;
                    }
                    _lastTorqueStepTick = 0;
                }
                else
                {
                    double magnitude = Math.Abs(DragTorquePercent);
                    int sign = ResolveTorqueSign();
                    double target = Math.Clamp(magnitude * sign, -300.0, 300.0);

                    if (_torqueRampStepNm <= 0.001)
                    {
                        // 关闭阶梯：直接阶跃
                        if (Math.Abs(target - _torqueCmdPercent) > 0.0001)
                        {
                            _torqueCmdPercent = target;
                            changed = true;
                        }
                        _lastTorqueStepTick = 0;
                    }
                    else
                    {
                        double stepPercent = RollerMath.NmToPercent(_torqueRampStepNm, EffectiveRatedTorqueNm);
                        if (stepPercent <= 0.0001) stepPercent = 1.0;

                        double diff = target - _torqueCmdPercent;
                        if (Math.Abs(diff) > 0.0001)
                        {
                            long now = Environment.TickCount64;
                            int interval = Math.Max(100, TorqueRampIntervalMs);

                            // 阶梯按“应走步数”推进：控制循环 / 模拟刷新粒度比 interval 粗时，
                            // 一次补齐多步，长期节奏仍严格等于 interval（例如 500 ms 一步）。
                            int steps;
                            if (_lastTorqueStepTick == 0)
                            {
                                _lastTorqueStepTick = now;
                                steps = 1;
                            }
                            else
                            {
                                steps = (int)((now - _lastTorqueStepTick) / interval);
                                if (steps > 0)
                                {
                                    steps = Math.Min(steps, 20);       // 长时间卡顿后最多补 20 步，避免一跳到位
                                    _lastTorqueStepTick += (long)steps * interval;
                                }
                            }

                            for (int i = 0; i < steps; i++)
                            {
                                diff = target - _torqueCmdPercent;
                                if (Math.Abs(diff) <= stepPercent)
                                {
                                    _torqueCmdPercent = target;
                                    break;
                                }
                                _torqueCmdPercent += Math.Sign(diff) * stepPercent;
                            }

                            if (steps > 0) changed = true;
                        }
                    }
                }
            }

            if (changed)
            {
                Log.Debug("转矩阶梯：给定 {Pct:F2}%（{Nm:F2} N·m），目标 {Target:F2}%，实测 {Rpm:F0} rpm",
                    _torqueCmdPercent,
                    RollerMath.PercentToNm(_torqueCmdPercent, EffectiveRatedTorqueNm),
                    DragTorquePercent,
                    ActualSpeedRpm);
                OnPropertyChanged(nameof(TorqueCommandPercent));
                OnPropertyChanged(nameof(TorqueCommandNm));
                OnPropertyChanged(nameof(TorqueCommandText));
            }
        }

        private void ResetTorqueRamp()
        {
            lock (_torqueRampLock)
            {
                _torqueCmdPercent = 0;
                _lastTorqueStepTick = 0;
                _torqueSignLocked = 0;
                _torqueSignPendingTick = 0;
            }
            OnPropertyChanged(nameof(TorqueCommandPercent));
            OnPropertyChanged(nameof(TorqueCommandNm));
            OnPropertyChanged(nameof(TorqueCommandText));
        }

        private async Task<bool> WriteTorqueCommandAsync(CancellationToken ct, bool forceZero = false)
        {
            double percent;

            if (forceZero)
            {
                ResetTorqueRamp();
                percent = 0;
            }
            else
            {
                lock (_torqueRampLock)
                {
                    percent = Math.Clamp(_torqueCmdPercent, -300.0, 300.0);
                }
            }

            return await WriteScaledAsync(Config.Drive.TorqueSetRegister, percent,
                Config.Drive.TorqueSetIs32Bit, Config.Drive.TorqueSetUnitPercent, ct);
        }

        private async Task<bool> WriteScaledAsync(int address, double value, bool is32Bit, double countsPerUnit, CancellationToken ct)
        {
            if (is32Bit)
            {
                long raw = (long)Math.Round(value * countsPerUnit);
                raw = Math.Clamp(raw, int.MinValue, int.MaxValue);

                ushort high = (ushort)((raw >> 16) & 0xFFFF);
                ushort low = (ushort)(raw & 0xFFFF);
                ushort[] words = Config.Drive.LowWordFirst
                    ? new[] { low, high }
                    : new[] { high, low };

                return await _serial.WriteMultipleRegistersAsync((ushort)address, words, ct);
            }

            int raw16 = (int)Math.Round(value * countsPerUnit);
            raw16 = Math.Clamp(raw16, short.MinValue, short.MaxValue);
            return await WriteRegisterAsync(address, unchecked((ushort)(short)raw16), ct);
        }

        private Task<bool> WriteRegisterAsync(int address, ushort value, CancellationToken ct) =>
            _serial.WriteSingleRegisterAsync((ushort)address, value, ct);

        private async Task EnterSpeedModeAsync(CancellationToken ct)
        {
            if (!Config.Drive.AutoSwitchMode || Simulation) return;

            await WriteRegisterAsync(Config.Drive.ControlModeRegister, (ushort)Config.Drive.SpeedModeValue, ct);
            await WriteRegisterAsync(Config.Drive.SpeedSourceRegister, (ushort)Config.Drive.SpeedSourceCommValue, ct);
        }

        private async Task EnterTorqueModeAsync(CancellationToken ct)
        {
            if (!Config.Drive.AutoSwitchMode || Simulation) return;

            await WriteRegisterAsync(Config.Drive.ControlModeRegister, (ushort)Config.Drive.TorqueModeValue, ct);
            await WriteRegisterAsync(Config.Drive.TorqueSourceRegister, (ushort)Config.Drive.TorqueSourceCommValue, ct);

            double limitRpm = RollerMath.KmhToRpm(Config.Safety.MaxSpeedKmh, RollerDiameterMm);
            ushort limit = (ushort)Math.Clamp((int)Math.Round(Math.Abs(limitRpm)), 0, 6000);
            await WriteRegisterAsync(Config.Drive.SpeedLimitPositiveRegister, limit, ct);
            await WriteRegisterAsync(Config.Drive.SpeedLimitNegativeRegister, limit, ct);

            // 被拖行工况下转矩方向与转速方向天然相反，飞车检测必然误报 Er.234。
            // IS650P 手册 Er.234 条目 NOTE：被拖、垂直轴工况下请设置 H0A-12=0 屏蔽飞车故障。
            if (Config.Drive.ShieldFlycarInTorqueMode)
            {
                bool shielded = await WriteRegisterAsync(Config.Drive.FlycarShieldRegister,
                    unchecked((ushort)(short)Config.Drive.FlycarShieldValue), ct);
                if (shielded)
                {
                    Log.Information("转矩模式：已写 H0A-12={Value}（0x{Addr:X4}）屏蔽飞车故障（被拖行工况必需）",
                        Config.Drive.FlycarShieldValue, Config.Drive.FlycarShieldRegister);
                }
                else
                {
                    Log.Warning("转矩模式：写 H0A-12 屏蔽飞车失败（0x{Addr:X4}），被拖行时可能报 Er.234",
                        Config.Drive.FlycarShieldRegister);
                }
            }
        }

        // ==================== 模拟 ====================
        private void SimulateStep()
        {
            RunOnUi(() =>
            {
                _simPhase += 0.05;

                double targetRpm;
                double targetTorquePercent;

                if (Mode == RunMode.Towing)
                {
                    targetRpm = IsEnabled
                        ? (_speedOverrideActive || _direction == 0
                            ? 0
                            : (_direction == 2 ? -TargetSpeedRpm : TargetSpeedRpm))
                        : 0;
                    targetTorquePercent = IsEnabled
                        ? 6 + 4 * Math.Sin(_simPhase) + _random.NextDouble() * 1.5
                        : 0;
                }
                else
                {
                    targetRpm = IsEnabled ? 950 + 60 * Math.Sin(_simPhase * 0.7) : 0;

                    // 模拟模式下也走同一个阶梯，便于演示爬坡过程
                    StepTorqueRamp(IsEnabled);
                    targetTorquePercent = IsEnabled ? TorqueCommandPercent : 0;
                }

                double noise = (_random.NextDouble() - 0.5) * (IsEnabled ? 4 : 0);
                _simRpm += (targetRpm - _simRpm) * 0.18 + noise;
                if (Math.Abs(_simRpm) < 0.5 && Math.Abs(targetRpm) < 0.5) _simRpm = 0;

                ActualSpeedRpm = _simRpm;
                ActualSpeedKmh = RollerMath.RpmToKmh(_simRpm, RollerDiameterMm);
                ActualTorquePercent += (targetTorquePercent - ActualTorquePercent) * 0.3;
                ActualTorqueNm = RollerMath.PercentToNm(ActualTorquePercent, EffectiveRatedTorqueNm);
                ActualPowerKw = RollerMath.PowerKw(ActualTorqueNm, _simRpm);

                CommQuality = "模拟";
                UpdateTrend();
            });
        }

        // ==================== 趋势 ====================
        private void UpdateTrend()
        {
            Push(_trendSpeed, ActualSpeedKmh);
            Push(_trendTorque, ActualTorquePercent);
            Push(_trendVolt, _busVoltageVolts);
            Push(_trendCurrent, _monCurrentA);

            TrendSpeedData = _trendSpeed.ToArray();
            TrendTorqueData = _trendTorque.ToArray();
            TrendVoltData = _trendVolt.ToArray();
            TrendCurrentData = _trendCurrent.ToArray();
        }

        private static void Push(List<double> history, double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) value = 0;
            history.Add(value);
            if (history.Count > TREND_CAPACITY) history.RemoveAt(0);
        }

        // ==================== 报文 ====================
        private static readonly Brush TxBrush = new SolidColorBrush(Color.FromRgb(0x17, 0x59, 0xC9));
        private static readonly Brush RxBrush = new SolidColorBrush(Color.FromRgb(0x0B, 0x7A, 0x4B));

        private void OnFrameSent(byte[] frame) => AddMessage("发送", frame, TxBrush);

        private void OnFrameReceived(byte[] frame) => AddMessage("接收", frame, RxBrush);

        private void AddMessage(string dir, byte[] data, Brush color)
        {
            if (_pollingTransaction && ControlFramesOnly) return;

            var time = DateTime.Now.ToString("HH:mm:ss.fff");
            var hex = string.Join(" ", data.Select(b => b.ToString("X2")));
            var decoded = DecodeFrame(data);

            RunOnUi(() =>
            {
                // 最新的始终插在最顶部，保证一眼看到刚发生的收发
                MessageList.Insert(0, new MessageItem
                {
                    Time = time,
                    Dir = dir,
                    Hex = hex,
                    Decoded = decoded,
                    DirColor = color,
                    DirBackground = color
                });

                while (MessageList.Count > 400) MessageList.RemoveAt(MessageList.Count - 1);
            });
        }

        /// <summary>按 Modbus-RTU 功能码给出一句可读说明，便于现场对照地址表。</summary>
        private static string DecodeFrame(byte[] d)
        {
            if (d.Length < 2) return "长度不足";

            int fc = d[1];

            if ((fc & 0x80) != 0)
            {
                int code = d.Length > 2 ? d[2] : 0;
                string desc = code switch
                {
                    0x01 => "非法功能码",
                    0x02 => "非法数据地址",
                    0x03 => "非法数据值",
                    0x04 => "从站故障",
                    _ => "未知异常"
                };
                return $"异常响应 0x{code:X2}（{desc}）";
            }

            switch (fc)
            {
                case 0x01:
                case 0x02:
                    if (d.Length == 8)
                    {
                        int addr = (d[2] << 8) | d[3];
                        int cnt = (d[4] << 8) | d[5];
                        return $"读{(fc == 0x01 ? "线圈" : "离散输入")} 0x{addr:X4} × {cnt}";
                    }
                    return d.Length >= 3 ? $"返回 {d[2]} 字节" : "";

                case 0x03:
                case 0x04:
                    if (d.Length == 8)
                    {
                        int addr = (d[2] << 8) | d[3];
                        int cnt = (d[4] << 8) | d[5];
                        return $"读{(fc == 0x03 ? "保持" : "输入")}寄存器 0x{addr:X4} × {cnt}";
                    }
                    if (d.Length >= 3)
                    {
                        int bytes = d[2];
                        return bytes == 2 && d.Length >= 5
                            ? $"返回 1 个寄存器 = 0x{((d[3] << 8) | d[4]):X4}（{(short)((d[3] << 8) | d[4])}）"
                            : $"返回 {bytes} 字节（{bytes / 2} 个寄存器）";
                    }
                    return "";

                case 0x05:
                    if (d.Length >= 8)
                    {
                        int addr = (d[2] << 8) | d[3];
                        bool on = ((d[4] << 8) | d[5]) == 0xFF00;
                        return $"写线圈 0x{addr:X4} = {(on ? "ON" : "OFF")}";
                    }
                    return "线圈写入回显";

                case 0x06:
                    if (d.Length >= 6)
                    {
                        int addr = (d[2] << 8) | d[3];
                        int val = (d[4] << 8) | d[5];
                        return $"写寄存器 0x{addr:X4} = 0x{val:X4}（{val}）";
                    }
                    return "";

                case 0x10:
                    if (d.Length >= 6)
                    {
                        int addr = (d[2] << 8) | d[3];
                        int cnt = (d[4] << 8) | d[5];
                        return d.Length > 8 ? $"写多寄存器 0x{addr:X4} × {cnt}" : $"写 {cnt} 个寄存器 @ 0x{addr:X4} 回显";
                    }
                    return "";
            }

            return $"功能码 0x{fc:X2}";
        }

        // ==================== 其它 ====================
        private void Status(string message, Brush brush)
        {
            Log.Debug("状态：{Message}", message);
            RunOnUi(() =>
            {
                StatusMessage = message;
                StatusBrush = brush;
            });
        }

        private static void RunOnUi(Action action)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess())
            {
                action();
            }
            else
            {
                dispatcher.BeginInvoke(action);
            }
        }

        private bool SetField<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
        {
            if (Equals(field, value)) return false;
            field = value;
            OnPropertyChanged(name);
            return true;
        }

        // ==================== 恢复默认 ====================
        private async Task ResetWorkDefaultsAsync()
        {
            TargetSpeedKmh = 30;
            DragTorqueNm = 2;
            TorqueRampStepNm = 0.5;
            RollerDiameterMm = 250;
            ResetTorqueRamp();

            if (IsEnabled)
            {
                await ApplySetpointsAsync();
                Status("工况已恢复默认（30 km/h / 2.0 N·m / Ø250 mm）并下发。", OkBrush);
            }
            else
            {
                SaveConfig();
                Status("工况已恢复默认：30.0 km/h、2.0 N·m、Ø250 mm，已写入配置。", OkBrush);
            }
        }

        private void ResetMotorDefaults()
        {
            MotorModel = MotorConfig.DefaultModel;
            RatedPowerKw = 12.5;
            RatedSpeedRpm = 2000;
            RatedTorqueNm = 60;
            Config.Motor.RatedCurrentA = 20.8;
            OnPropertyChanged(nameof(MotorSummary));
            SaveConfig();
            Status("电机参数已恢复默认：ISMG1-12D20CD-A334FA / 12.5 kW / 2000 rpm / 60 N·m / 20.8 A。", OkBrush);
        }

        private void SaveConfig()
        {
            Config.Work.Mode = Mode;
            Config.Work.TargetSpeedKmh = TargetSpeedKmh;
            Config.Work.DragTorqueNm = DragTorqueNm;
            Config.Work.TorqueRampStepNm = TorqueRampStepNm;
            Config.Motor.Model = MotorModel;
            Config.Roller.DiameterMm = RollerDiameterMm;
            Config.Ui.ControlFramesOnly = ControlFramesOnly;
            Config.Ui.Simulation = Simulation;
            Config.Save();
        }

        public void Dispose()
        {
            try
            {
                SaveConfig();
                StopLoops();
                if (IsEnabled) WriteControlWordAsync(CancellationToken.None).Wait(300);
            }
            catch { }
            _serial.Dispose();
        }
    }
}

