using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Events;
using Serilog.Sinks.SystemConsole.Themes;
using System.IO;
using System.Windows;
using Testbench.ViewModels;


namespace Testbench
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App : Application
    {
        public readonly IHost _host;

        public static Serilog.ILogger? specialLogger;

        public static string appName = "Testbench";
        public App()
        {
            _host = Host.CreateDefaultBuilder()
                .ConfigureLogging(builder =>
                {
                    builder.ClearProviders();
                    builder.AddDebug();
                    builder.SetMinimumLevel(LogLevel.Information);
                })
                .ConfigureServices((hostContext, services) =>
                {
                    services.AddTransient<MainWindowViewModel>();

                    services.AddSingleton<OperationViewModel>();

                    // Register the device bind window
                    services.AddSingleton(services => new MainWindow()
                    {
                        DataContext = services.GetRequiredService<MainWindowViewModel>()
                    });
                })
                .Build();
        }


        protected override void OnExit(ExitEventArgs e)
        {
            Log.Information("================ Testbench 退出 (code {Code}) ================", e.ApplicationExitCode);
            Log.CloseAndFlush();
            (specialLogger as IDisposable)?.Dispose();
            base.OnExit(e);
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            // 全局异常兜底：任何未捕获异常都写进主日志，便于事后判断是程序缺陷还是设备/通讯问题。
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                Log.Fatal(args.ExceptionObject as Exception, "未处理异常（AppDomain），进程即将结束");
                Log.CloseAndFlush();
            };
            DispatcherUnhandledException += (_, args) =>
            {
                Log.Fatal(args.Exception, "未处理异常（UI 线程）");
                Log.CloseAndFlush();
            };
            TaskScheduler.UnobservedTaskException += (_, args) =>
            {
                Log.Error(args.Exception, "未观察的任务异常");
                args.SetObserved();
            };

            // 部分工控机 / 远程桌面下 WPF 硬件加速会让整窗白屏，
            // 配置里打开 Ui.SoftwareRendering 即可强制软件渲染（必须在建窗之前设置）。
            try
            {
                bool forceSoftware = Model.AppConfig.Load().Ui.SoftwareRendering
                                     || SystemParameters.IsRemoteSession;

                if (forceSoftware)
                {
                    System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
                }
            }
            catch { }


            // 获取 LocalApplicationData 路径并构建日志目录
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string logsDirectory = Path.Combine(localAppData, appName, "logs");
            // 确保日志目录存在（Serilog 不会自动创建）
            Directory.CreateDirectory(logsDirectory);

            // 主日志文件路径（每日滚动）
            string mainLogPath = Path.Combine(logsDirectory, "log-.txt");

            // 报文日志文件路径（每小时滚动）
            string generalLogPath = Path.Combine(logsDirectory, "Data-.txt");
            // Initialize the logger.
            Log.Logger = new LoggerConfiguration()
                .MinimumLevel.Debug()
                .MinimumLevel.Override("Microsoft", LogEventLevel.Information)
                .Enrich.FromLogContext()
                .Enrich.WithProcessId()
                .Enrich.WithThreadId()
                .WriteTo.File(
                    path: mainLogPath,
                    outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] [{ProcessId}] [{ThreadId}] {Message:lj}{NewLine}{Exception}",
                    rollingInterval: RollingInterval.Day,
                    flushToDiskInterval: TimeSpan.FromSeconds(5),
                    retainedFileCountLimit: 31)
                .WriteTo.Console(
                    outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] [{ProcessId}] [{ThreadId}] {Message:lj}{NewLine}{Exception}",
                    theme: AnsiConsoleTheme.Code)  // 可选：使用代码主题以提升可读性
                .CreateLogger();
            specialLogger = new LoggerConfiguration()
                 .WriteTo.Async(async => async.File(
                        path: generalLogPath,
                        outputTemplate: "{Message:lj}{NewLine}",
                        rollingInterval: RollingInterval.Hour,
                        retainedFileCountLimit: 31,
                        buffered: true, // 启用缓冲
                        flushToDiskInterval: TimeSpan.FromSeconds(2), // 每 2 秒刷盘，断电也能留下最近的帧
                        fileSizeLimitBytes: 50_000_000 // 单个文件上限 50MB，超出后按小时滚动继续写
                    ))
                 .CreateLogger();

            // Set the main windows and show it.
            MainWindow = _host.Services.GetRequiredService<MainWindow>();

            var cfgForLog = Model.AppConfig.Load();
            Log.Information("================ Testbench 启动 ================");
            Log.Information("版本 {Version}，进程 {Pid}，OS {Os}，.NET {Fx}",
                typeof(App).Assembly.GetName().Version?.ToString(),
                Environment.ProcessId,
                Environment.OSVersion.VersionString,
                Environment.Version);
            Log.Information("日志目录 {Dir}", logsDirectory);
            Log.Information("配置 {Config}：模式 {Mode}，模拟 {Sim}，软件渲染 {Soft}，串口 {Port}，报文日志含轮询 {Poll}",
                Model.AppConfig.ConfigPath, cfgForLog.Work.Mode, cfgForLog.Ui.Simulation,
                cfgForLog.Ui.SoftwareRendering, cfgForLog.Serial.PortName, cfgForLog.Drive.LogPollingFrames);

            MainWindow.Show();
            base.OnStartup(e);
        }
    }

}
