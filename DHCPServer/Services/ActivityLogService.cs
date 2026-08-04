using Serilog;
using Serilog.Core;
using System.IO;
using System.Text;

namespace DHCPServer.Services;

public sealed class ActivityLogService : IDisposable
{
    private const int RetainedLogFileCount = 7;
    private readonly Logger logger;

    /// <summary>
    /// 활동 로그 폴더와 Serilog 일 단위 파일 로거를 초기화합니다.
    /// </summary>
    public ActivityLogService()
    {
        LogDirectoryPath = Path.Combine(AppContext.BaseDirectory, $"Logs");
        Directory.CreateDirectory(LogDirectoryPath);

        var logFilePath = Path.Combine(LogDirectoryPath, $"activity-.txt");
        logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(
                logFilePath,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: RetainedLogFileCount,
                encoding: Encoding.UTF8,
                outputTemplate: $"{{Timestamp:yyyy-MM-dd HH:mm:ss.fff}} [{{Level:u3}}] {{Message:lj}}{{NewLine}}{{Exception}}")
            .CreateLogger();
    }

    /// <summary>
    /// 활동 로그 파일이 저장되는 폴더 경로입니다.
    /// </summary>
    public string LogDirectoryPath { get; }

    /// <summary>
    /// 활동 메시지를 정보 수준으로 파일에 기록합니다.
    /// </summary>
    public void Write(string message)
    {
        logger.Information($"{{Message}}", message);
    }

    /// <summary>
    /// Serilog 파일 로거의 버퍼와 파일 핸들을 해제합니다.
    /// </summary>
    public void Dispose()
    {
        logger.Dispose();
    }
}
